using System.Runtime.CompilerServices;

namespace MusicSync.PcServer.Tests.Discovery;

/// <summary>
/// Hosty testowe serwera nie otwierają UDP 5223 na wszystkich kartach sieciowych (sieć właściciela, kolizje
/// z działającym serwerem i między równoległymi testami). Zmienna środowiskowa trafia do konfiguracji
/// każdego hosta; test, który sprawdza wyszukiwanie, włącza je jawnie na losowym porcie.
/// </summary>
internal static class DiscoveryTestHostIsolation
{
    public const string EnabledVariable = "Server__Discovery__Enabled";

    [ModuleInitializer]
    internal static void Initialize() => Environment.SetEnvironmentVariable(EnabledVariable, "false");
}
