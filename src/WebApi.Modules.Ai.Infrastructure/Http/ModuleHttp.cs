using System.Net;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// The module's one HTTP handler, for the model servers and for the calls to Content and DynamicFields: a singleton of
/// the module's container, disposed with it.
/// <para>
/// Not <c>IHttpClientFactory</c>: the factory keeps each handler it creates alive on a timer until the handler's lifetime
/// ends (two minutes by default), and that timer keeps the factory, the module's container and so the module's
/// AssemblyLoadContext reachable for as long, so the module would not unload. One pooled <see cref="SocketsHttpHandler"/>
/// gives the same connection reuse, and its <see cref="SocketsHttpHandler.PooledConnectionLifetime"/> picks up DNS
/// changes (the reason the factory rotates handlers).
/// </para>
/// </summary>
public sealed class ModuleHttp : IDisposable
{
    private readonly SocketsHttpHandler _handler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AutomaticDecompression = DecompressionMethods.All
    };

    /// <summary>A client over the shared handler; disposing it leaves the handler open.</summary>
    public HttpClient Create(TimeSpan timeout) => new(_handler, disposeHandler: false) { Timeout = timeout };

    public void Dispose() => _handler.Dispose();
}
