// Ai playground: a small platform with this repo's module in it, for local development. Two loops:
//
//   dev (default, launch profile "dev"): the WebApi loads the module, and its client parts, straight from their build
//     output (Modules:Local and ClientModules:Local, Development only). Change code, rebuild, restart the "webapi" resource in the dashboard (or F5 again): the new
//     build is installed and active, with no packing or uploading.
//   install (launch profile "install"): the platform starts without the module, as in production. Every build zips
//     the module to playground/out/ai.zip and copies its client parts to playground/out/client; upload the zip on
//     the client's Host Modules page (http://localhost:5070, sign in as the dev platform admin) and activate it, then
//     the two dlls on the Client Modules page (the API client first). This runs the real install path before a release.
//
//   postgres ─► identity (5090)    tenant store + tenant databases + identity database, one server
//            └► webapi (5080)  ◄── blzwebclient (5070)
//   ollama (11434) ◄── webapi      the local model (Ai:Ollama:Endpoint); or your own Ollama with Playground:OllamaEndpoint
//
// The platform's projects build from the ModularBlazor.Platform checkout next to this repo (Ai.Playground.csproj).
// It uses the same ports as the platform's Hybird lab (the client and identity are registered for them), so stop the
// lab, and any other module's playground, first. Data stays in the Docker volume "ai-playground-data" and in
// playground/.data (the module catalogs).

using System.Reflection;

var builder = DistributedApplication.CreateBuilder(args);

var mode = (builder.Configuration["Playground:Mode"] ?? "dev").Trim().ToLowerInvariant();
if (mode is not ("dev" or "install"))
    throw new InvalidOperationException($"Playground:Mode '{mode}' is not supported: use dev or install.");

// Fixed by the platform: the identity service registers the client's callbacks on 5070 and the client calls the API on
// 5080 (the Hybird gateway's port; here the one WebApi answers on it directly).
const int IdentityPort = 5090;
const int WebApiPort = 5080;
const int ClientPort = 5070;
const string Issuer = "http://localhost:5090/";
const string ClientOrigin = "http://localhost:5070";

// One PostgreSQL server, named like the lab's ("tenant-data"): the tenant store, the identity database and the tenants'
// databases. In Development the platform seeds the tenants acme and globex on it.
var tenantData = builder.AddPostgres("tenant-data")
    .WithDataVolume("ai-playground-data")
    .WithPgAdmin();
var tenantStore = tenantData.AddDatabase("TenantStore", databaseName: "PlaygroundTenants");
var identityDb = tenantData.AddDatabase("identity-db", databaseName: "identity");

// Development settings of the identity service: dev accounts (admin@modular.local, ...) and the dev client secrets.
var identity = builder.AddProject<Projects.WebApi_Identity_Server>("identity", launchProfileName: null)
    .WithHttpEndpoint(port: IdentityPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Identity__Issuer", Issuer)
    .WithReference(identityDb, connectionName: "identity").WaitFor(identityDb)
    .WithHttpHealthCheck("/health");

// The local model server. Playground:OllamaEndpoint uses an Ollama you already run (e.g. http://localhost:11434);
// otherwise a container with the models in the volume "ai-playground-ollama" (GPU when Docker has one). Pull the
// models once: docker exec <ollama container> ollama pull qwen3:8b (and qwen3:14b for structured answers, 16 GB+).
var ollamaEndpoint = builder.Configuration["Playground:OllamaEndpoint"];
IResourceBuilder<ContainerResource>? ollama = null;
if (string.IsNullOrWhiteSpace(ollamaEndpoint))
{
    ollama = builder.AddContainer("ollama", "ollama/ollama", "0.9.0")
        .WithVolume("ai-playground-ollama", "/root/.ollama")
        .WithHttpEndpoint(port: 11434, targetPort: 11434, name: "http")
        .WithContainerRuntimeArgs("--gpus=all");
    ollamaEndpoint = "http://localhost:11434";
}

var data = Metadata("PlaygroundData");
var catalog = Path.Combine(data, mode == "dev" ? "modules" : "modules-install");
// The client-modules core module keeps its catalog in a folder relative to the WebApi, i.e. inside the platform
// checkout; keep the playground's in playground/.data instead (a host override, Modules:Settings:{id}:{key}).
var clientCatalog = Path.Combine(data, mode == "dev" ? "client-modules" : "client-modules-install");
var webApi = builder.AddProject<Projects.WebApi>("webapi", launchProfileName: null)
    .WithHttpEndpoint(port: WebApiPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Modules__Pool", "playground")
    .WithEnvironment("Modules__Role", "Api")
    // Every module the platform ships plus this one; the catalog lives in this repo, not in the platform checkout.
    .WithEnvironment("Modules__Path", catalog)
    .WithEnvironment("Modules__Settings__client-modules__ClientModules__Path", clientCatalog)
    .WithReference(tenantStore).WaitFor(tenantStore)
    .WithEnvironment("DatabaseServers__TenantStore__Provider", "PostgreSql")
    .WithReference(tenantData)
    .WithEnvironment("DatabaseServers__tenant-data__Provider", "PostgreSql")
    .WithEnvironment("Auth__Authority", Issuer)
    .WithEnvironment("Auth__Audience", "modular-webapi")
    .WithEnvironment("Cors__AllowedOrigins__0", ClientOrigin)
    // Development only (Access:DevGrants): the module's permissions for the dev accounts of tenant acme, written as
    // ordinary grants (source "dev") the first time each one calls the API there.
    .WithEnvironment("Access__DevGrants__0__Tenant", "acme")
    .WithEnvironment("Access__DevGrants__0__Email", "acme-admin@modular.local")
    .WithEnvironment("Access__DevGrants__0__Permissions__0", "ai.*")
    .WithEnvironment("Access__DevGrants__1__Tenant", "acme")
    .WithEnvironment("Access__DevGrants__1__Email", "editor@modular.local")
    .WithEnvironment("Access__DevGrants__1__Permissions__0", "ai.use")
    // The module's settings: its model, and where it calls Content and DynamicFields as the user (this WebApi; install
    // those modules too to try the SEO suggestions).
    .WithEnvironment("Modules__Settings__ai__Ai__Ollama__Endpoint", ollamaEndpoint)
    // Playground:ChatModel picks a smaller model on a small GPU, e.g. qwen3:4b on 6-8 GB.
    .WithEnvironment("Modules__Settings__ai__Ai__Ollama__ChatModel", builder.Configuration["Playground:ChatModel"] ?? "qwen3:8b")
    .WithEnvironment("Modules__Settings__ai__Ai__ApiBaseUrl", "http://localhost:" + WebApiPort)
    .WaitFor(identity)
    .WithHttpHealthCheck("/health");
if (ollama is not null) webApi.WaitFor(ollama);
if (mode == "dev")
{
    // The server part from its build output (Modules:Local), and the client parts too (the client-modules module's
    // ClientModules:Local, set through a host override): every start installs what changed, the API client first.
    // Sign in on http://localhost:5070 as acme-admin@modular.local and open Ai (/ai).
    const string ClientLocal = "Modules__Settings__client-modules__ClientModules__Local__";
    webApi.WithEnvironment("Modules__Local__ai", Metadata("ModuleOutput"))
        .WithEnvironment(ClientLocal + "WebApi.Modules.Ai.Client", Metadata("ApiClientOutput"))
        .WithEnvironment(ClientLocal + "Module.Ai", Metadata("UiOutput"));

    // The modules the assistant works with, each loaded from a built checkout next to this repo (Debug build), or from
    // Playground:<Name>=<path>. A module that is not built is skipped with a note.
    //   DynamicFields    the post kinds, their seo group and the edit-content dialog (Apply)
    //   Content          the posts the assistant reads and Apply saves
    //   Keywords         the concepts the keyword picker chooses
    //   ContentDesigner  the studio, whose dock shows the Assistant panel
    //   Organization     the units Content files posts in (Central mode, its connector pointed at itself)
    // Folder parts (a module with a private assembly) are installed as a folder.
    var siblings = new (string Name, string Id, string[] ClientParts, string[] FolderParts, string AdminGrant)[]
    {
        ("DynamicFields", "dynamicfields", ["WebApi.Modules.DynamicFields.Client", "Module.DynamicFields"], [], "dynamicfields.*"),
        ("Content", "content", ["WebApi.Modules.Content.Client", "Module.Content"], [], "content.*"),
        ("Keywords", "keywords", ["WebApi.Modules.Keywords.Client", "Module.Keywords"], [], "keywords.*"),
        ("ContentDesigner", "contentdesigner", ["WebApi.Modules.ContentDesigner.Client"], ["Module.ContentDesigner"], "contentdesigner.*"),
        ("Organization", "organization", ["WebApi.Modules.Organization.Client", "Module.Organization"], [], "org.*"),
    };
    var adminPermission = 1;
    foreach (var (name, id, clientParts, folderParts, adminGrant) in siblings)
    {
        var root = Path.GetFullPath(builder.Configuration[$"Playground:{name}"] ?? Path.Combine(Metadata("RepoRoot"), "..", $"Module.{name}"));
        var web = Path.Combine(root, "src", $"WebApi.Modules.{name}.Web", "bin", "Debug", "net10.0");
        string Bin(string part) => Path.Combine(root, "src", part, "bin", "Debug", "net10.0");
        var parts = clientParts.Select(p => (Part: p, Path: Path.Combine(Bin(p), $"soft.square.net.{p}.dll")))
            .Concat(folderParts.Select(p => (Part: p, Path: Bin(p) + Path.DirectorySeparatorChar))).ToArray();
        if (!File.Exists(Path.Combine(web, $"soft.square.net.WebApi.Modules.{name}.Web.dll"))
            || clientParts.Any(p => !File.Exists(Path.Combine(Bin(p), $"soft.square.net.{p}.dll")))
            || folderParts.Any(p => !File.Exists(Path.Combine(Bin(p), $"soft.square.net.{p}.dll"))))
        {
            Console.WriteLine($"{name}: no Debug build in {root}; build it (dotnet build) to load it beside Ai.");
            continue;
        }

        Console.WriteLine($"{name}: loading the module built in {root}.");
        webApi.WithEnvironment($"Modules__Local__{id}", web + Path.DirectorySeparatorChar)
            .WithEnvironment($"Access__DevGrants__0__Permissions__{adminPermission++}", adminGrant);
        foreach (var (part, path) in parts)
            webApi.WithEnvironment(ClientLocal + part, path);
        if (id == "organization")
        {
            // DEVELOPMENT ONLY: this secret is a playground value, never reuse it. The identity service's one configurable
            // service client (Identity:ElsaClient; no Elsa runs here) is the connector's.
            const string ConnectorClientId = "organization-connector";
            const string ConnectorSecret = "dev-organization-connector-secret";
            const string Org = "Modules__Settings__organization__Organization__";
            identity.WithEnvironment("Identity__ElsaClient__ClientId", ConnectorClientId)
                .WithEnvironment("Identity__ElsaClient__ClientSecret", ConnectorSecret);
            webApi.WithEnvironment("Platform__DeploymentId", "playground")
                .WithEnvironment("Tenancy__Seeds__Interval", "00:00:15")
                .WithEnvironment(Org + "Mode", "Central")
                .WithEnvironment(Org + "TrustedIssuers", Issuer)
                .WithEnvironment(Org + "ServiceClients", ConnectorClientId)
                .WithEnvironment(Org + "CentralUrl", "http://localhost:" + WebApiPort + "/api/organization/")
                .WithEnvironment(Org + "TokenEndpoint", Issuer + "connect/token")
                .WithEnvironment(Org + "ClientId", ConnectorClientId)
                .WithEnvironment(Org + "ClientScope", "api")
                .WithEnvironment(Org + "ClientSecret", ConnectorSecret)
                .WithEnvironment(Org + "PollInterval", "00:00:05");
        }
    }
}

builder.AddProject<Projects.ModularBlazor_BlzWebClient>("blzwebclient", launchProfileName: null)
    .WithHttpEndpoint(port: ClientPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WaitFor(identity)
    .WaitFor(webApi);

if (mode == "install")
    Console.WriteLine($"Install loop: upload {Metadata("ModulePackage")} on {ClientOrigin}/host-modules and activate it, then the client parts (out/client, API client first) on {ClientOrigin}/client-modules.");

builder.Build().Run();

// Paths the project file computes (AssemblyMetadata in Ai.Playground.csproj).
static string Metadata(string key) =>
    Assembly.GetEntryAssembly()!.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;
