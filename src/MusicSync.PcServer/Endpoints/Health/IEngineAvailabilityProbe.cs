namespace MusicSync.PcServer.Endpoints.Health;

/// <summary>Sprawdza, które silniki pobierania są gotowe do pracy.</summary>
public interface IEngineAvailabilityProbe
{
    Task<EngineAvailability> GetAsync(CancellationToken cancellationToken = default);
}
