using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests;

/// <summary>
/// The module unloads: its build output is loaded the way the platform loads it (a collectible AssemblyLoadContext
/// that takes the module's own files, the host-shared ones coming from the default context), its infrastructure is
/// built and used (the job runner started and stopped, an Ollama client created and disposed, the Content and
/// DynamicFields readers created, the GPU gate entered),
/// then the container is disposed and the context unloaded. A static, an event handler or a timer that outlived the
/// module would keep the context alive and fail the test.
/// </summary>
public sealed class ModuleUnloadTests
{
    private const string Root = "soft.square.net.WebApi.Modules.Ai";

    [Fact]
    public async Task The_module_unloads_after_its_infrastructure_ran()
    {
        var output = ModuleOutput();
        File.Exists(Path.Combine(output, $"{Root}.Infrastructure.dll")).ShouldBeTrue($"Build the module first: {output}");

        var context = await LoadUseAndUnloadAsync(output);

        for (var i = 0; context.IsAlive && i < 20; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(50);
        }

        context.IsAlive.ShouldBeFalse("Something still holds the module's AssemblyLoadContext.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadUseAndUnloadAsync(string output)
    {
        var context = new ModuleContext(output);
        var infrastructure = context.LoadFromAssemblyPath(Path.Combine(output, $"{Root}.Infrastructure.dll"));
        var useCases = context.LoadFromAssemblyName(new AssemblyName($"{Root}.UseCases"));
        useCases.Location.ShouldStartWith(output, Case.Insensitive); // the module's copy, not the test's

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.AddDataProtection();
        services.AddSingleton(TimeProvider.System);
        // The host's tenant directory (the behavior purge job loops over it): no tenants here.
        services.AddSingleton(NSubstitute.Substitute.For<soft.square.net.WebApi.Contracts.Tenancy.ITenantDirectory>());
        infrastructure.GetType($"{Root}.Infrastructure.InfrastructureServiceExtensions", throwOnError: true)!
            .GetMethod("AddInfrastructureServices")!.Invoke(null, [services]);

        var provider = services.BuildServiceProvider();
        await using (provider)
        {
            var hosted = provider.GetServices<IHostedService>().ToList();
            hosted.ShouldNotBeEmpty();
            foreach (var service in hosted) await service.StartAsync(CancellationToken.None);

            var factoryType = useCases.GetType($"{Root}.UseCases.IChatClientFactory", throwOnError: true)!;
            var factory = provider.GetRequiredService(factoryType);
            var routeType = useCases.GetType($"{Root}.UseCases.Routing.RouteDecision", throwOnError: true)!;
            var routeArgs = new object?[] { "ollama", null, "http://localhost:11434", "qwen3:8b", false, null, null, null, null, null, null,
                Enum.ToObject(context.LoadFromAssemblyName(new AssemblyName($"{Root}.Core")).GetType($"{Root}.Core.RoutingMode", throwOnError: true)!, 0), null };
            var route = Activator.CreateInstance(routeType, routeArgs);
            var client = (IDisposable)factoryType.GetMethod("Create")!.Invoke(factory, [route, "acme"])!;
            client.Dispose();

            // An external client too (the A4 adapter, with its redaction wrapper), with a key protected by the module's own protector.
            var protectorType = useCases.GetType($"{Root}.UseCases.ISecretProtector", throwOnError: true)!;
            var protectedKey = (string)protectorType.GetMethod("Protect")!.Invoke(provider.GetRequiredService(protectorType), ["acme", "sk-test-0000000000"])!;
            routeArgs[0] = "openai-compatible";
            routeArgs[2] = "http://127.0.0.1:9";
            routeArgs[4] = true;
            routeArgs[5] = protectedKey;
            var external = (IDisposable)factoryType.GetMethod("Create")!.Invoke(factory, [Activator.CreateInstance(routeType, routeArgs), "acme"])!;
            external.Dispose();

            // And an Azure OpenAI deployment (same adapter, its own address and header).
            routeArgs[0] = "azure-openai";
            routeArgs[12] = "2024-10-21";
            var azure = (IDisposable)factoryType.GetMethod("Create")!.Invoke(factory, [Activator.CreateInstance(routeType, routeArgs), "acme"])!;
            azure.Dispose();

            foreach (var port in new[] { "Seo.IPostReader", "Seo.IFieldCatalog" })
                provider.GetRequiredService(useCases.GetType($"{Root}.UseCases.{port}", throwOnError: true)!).ShouldNotBeNull();

            var gateType = useCases.GetType($"{Root}.UseCases.IModelGate", throwOnError: true)!;
            var priority = Enum.ToObject(useCases.GetType($"{Root}.UseCases.ModelPriority", throwOnError: true)!, 0);
            var entering = gateType.GetMethod("EnterAsync")!.Invoke(provider.GetRequiredService(gateType), [priority, CancellationToken.None])!;
            var slot = (IAsyncDisposable)await (Task<IAsyncDisposable>)entering.GetType().GetMethod("AsTask")!.Invoke(entering, null)!;
            await slot.DisposeAsync();

            foreach (var service in hosted) await service.StopAsync(CancellationToken.None);
        }

        var weak = new WeakReference(context);
        context.Unload();
        return weak;
    }

    /// <summary>The module's files from its folder; everything else (the host-shared assemblies) from the default context.</summary>
    private sealed class ModuleContext(string folder) : AssemblyLoadContext("ai-unload-test", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            var path = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    /// <summary>src/WebApi.Modules.Ai.Web/bin/{configuration}/net10.0/: what the playground and the package take.</summary>
    private static string ModuleOutput()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = here.Name;
        var configuration = here.Parent!.Name;
        var repo = here;
        while (repo is not null && !Directory.Exists(Path.Combine(repo.FullName, "src", $"WebApi.Modules.Ai.Web"))) repo = repo.Parent;
        repo.ShouldNotBeNull("The repository root was not found above the test output.");
        return Path.Combine(repo.FullName, "src", "WebApi.Modules.Ai.Web", "bin", configuration, framework) + Path.DirectorySeparatorChar;
    }
}
