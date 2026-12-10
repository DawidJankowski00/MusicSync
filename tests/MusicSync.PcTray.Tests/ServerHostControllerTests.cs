using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Options;
using MusicSync.PcServer.Auth;
using MusicSync.PcTray.Hosting;

namespace MusicSync.PcTray.Tests;

/// <summary>Stany serwera i ponowny start na atrapie hosta (logika bez sieci).</summary>
public sealed class ServerHostControllerTests : IDisposable
{
    private readonly UiCultureScope _culture = new("pl-PL");

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Start_reports_starting_then_running_with_addresses()
    {
        var factory = new FakeFactory();
        await using var controller = new ServerHostController(factory);
        var seen = new List<ServerHostState>();
        controller.StatusChanged += status => seen.Add(status.State);

        await controller.StartAsync();

        Assert.Equal([ServerHostState.Starting, ServerHostState.Running], seen);
        Assert.Equal(["http://0.0.0.0:5222"], controller.Status.Addresses);
        Assert.Single(factory.Created);
    }

    [Fact]
    public async Task Second_start_while_running_does_not_create_another_server()
    {
        var factory = new FakeFactory();
        await using var controller = new ServerHostController(factory);

        await controller.StartAsync();
        await controller.StartAsync();

        Assert.Single(factory.Created);
    }

    [Fact]
    public async Task Restart_stops_and_disposes_the_old_server_before_starting_a_new_one()
    {
        var factory = new FakeFactory();
        await using var controller = new ServerHostController(factory);
        await controller.StartAsync();

        await controller.RestartAsync();

        Assert.Equal(2, factory.Created.Count);
        var (first, second) = (factory.Created[0], factory.Created[1]);
        Assert.True(first.Stopped);
        Assert.True(first.Disposed);
        Assert.True(first.DisposedAt < second.StartedAt);
        Assert.Equal(ServerHostState.Running, controller.Status.State);
    }

    [Fact]
    public async Task Missing_api_key_becomes_missing_key_state_and_releases_the_host()
    {
        var factory = new FakeFactory
        {
            StartFailure = () => new OptionsValidationException(
                "ServerOptions",
                typeof(ServerOptions),
                [ServerOptions.MissingApiKeyMessage])
        };
        await using var controller = new ServerHostController(factory);

        await controller.StartAsync();

        Assert.Equal(ServerHostState.MissingApiKey, controller.Status.State);
        Assert.Contains("Konfigurację", controller.Status.Message);
        Assert.True(factory.Created.Single().Disposed);
    }

    [Fact]
    public async Task Port_in_use_becomes_failed_state_with_plain_message()
    {
        var factory = new FakeFactory
        {
            StartFailure = () => new IOException(
                "Failed to bind to address http://0.0.0.0:5222.",
                new AddressInUseException("Only one usage of each socket address is normally permitted."))
        };
        await using var controller = new ServerHostController(factory);

        await controller.StartAsync();

        Assert.Equal(ServerHostState.Failed, controller.Status.State);
        Assert.Contains("Port serwera jest zajęty", controller.Status.Message);
    }

    [Fact]
    public async Task Broken_configuration_file_while_building_becomes_failed_state_and_retry_works()
    {
        var factory = new FakeFactory
        {
            CreateFailure = () => new InvalidDataException("Failed to load configuration from file 'C:\\x\\appsettings.Local.json'.")
        };
        await using var controller = new ServerHostController(factory);

        await controller.StartAsync();

        Assert.Equal(ServerHostState.Failed, controller.Status.State);
        Assert.Contains("Plik konfiguracji jest uszkodzony", controller.Status.Message);

        // Użytkownik poprawił plik i wybrał „Uruchom ponownie serwer”.
        factory.CreateFailure = null;
        await controller.RestartAsync();

        Assert.Equal(ServerHostState.Running, controller.Status.State);
    }

    [Fact]
    public async Task Stop_stops_the_server_and_reports_stopped()
    {
        var factory = new FakeFactory();
        var controller = new ServerHostController(factory);
        await controller.StartAsync();

        await controller.StopAsync();

        Assert.Equal(ServerHostState.Stopped, controller.Status.State);
        Assert.True(factory.Created.Single().Stopped);
        Assert.True(factory.Created.Single().Disposed);
        await controller.DisposeAsync();
    }

    [Fact]
    public async Task Concurrent_restart_requests_run_one_after_another()
    {
        var factory = new FakeFactory { StartDelay = TimeSpan.FromMilliseconds(50) };
        await using var controller = new ServerHostController(factory);
        await controller.StartAsync();

        await Task.WhenAll(controller.RestartAsync(), controller.RestartAsync(), controller.RestartAsync());

        // Jeden działający serwer na końcu; wszystkie poprzednie zatrzymane — nigdy dwa naraz na tym samym porcie.
        Assert.Equal(4, factory.Created.Count);
        Assert.Equal(1, factory.Created.Count(instance => !instance.Disposed));
        Assert.Equal(1, factory.MaxRunningAtOnce);
    }

    private sealed class FakeFactory : IServerInstanceFactory
    {
        private int _running;

        public List<FakeInstance> Created { get; } = [];

        public Func<Exception>? StartFailure { get; set; }

        public Func<Exception>? CreateFailure { get; set; }

        public TimeSpan StartDelay { get; set; }

        public int MaxRunningAtOnce { get; private set; }

        public IServerInstance Create()
        {
            if (CreateFailure is not null)
            {
                throw CreateFailure();
            }

            var instance = new FakeInstance(this);
            lock (Created)
            {
                Created.Add(instance);
            }

            return instance;
        }

        internal void OnStarted()
        {
            var now = Interlocked.Increment(ref _running);
            MaxRunningAtOnce = Math.Max(MaxRunningAtOnce, now);
        }

        internal void OnStopped() => Interlocked.Decrement(ref _running);
    }

    private sealed class FakeInstance(FakeFactory factory) : IServerInstance
    {
        private static long _clock;
        private bool _counted;

        public bool Stopped { get; private set; }

        public bool Disposed { get; private set; }

        public long StartedAt { get; private set; }

        public long DisposedAt { get; private set; }

        public IReadOnlyList<string> Addresses { get; } = ["http://0.0.0.0:5222"];

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (factory.StartDelay > TimeSpan.Zero)
            {
                await Task.Delay(factory.StartDelay, cancellationToken);
            }

            if (factory.StartFailure is not null)
            {
                throw factory.StartFailure();
            }

            StartedAt = Interlocked.Increment(ref _clock);
            _counted = true;
            factory.OnStarted();
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (_counted && !Disposed)
            {
                factory.OnStopped();
            }

            Disposed = true;
            DisposedAt = Interlocked.Increment(ref _clock);
            return ValueTask.CompletedTask;
        }
    }
}
