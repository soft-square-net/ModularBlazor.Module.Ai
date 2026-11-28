using soft.square.net.Module.Ai.Panels;
using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.Shell;

// Default settings of this client module: read by the WebApi's client-modules core module when the file is uploaded.
// Open to every signed-in user: what each one may do is decided by the API (ai.* permissions in the user's
// tenant), and the page shows its answer. The API is tenant-bound, so sign in to a tenant to use it.
[assembly: ClientModule(Name = "Ai", Layout = "default", RoutePrefixes = new[] { "ai" },
    Dependencies = new[] { "WebApi.Modules.Ai.Client" }, Styles = new[] { "ai.css" },
    NavTitle = "AI assistant", NavHref = "ai", NavOrder = 50)]

// The assistant in the Content Designer studio, for the open post. The studio lists it from the catalog (only for users
// with ai.use) before this module is downloaded, and loads the module when the panel is first shown.
[assembly: DockPanel("assistant", "Assistant", typeof(AssistantPanel), ForStudio = soft.square.net.Module.Ai.AiStudio.Studio,
    ForContext = new[] { soft.square.net.Module.Ai.AiStudio.Post }, Area = "right", Icon = "sparkles", Order = 60,
    Permissions = new[] { "ai.use" })]

namespace soft.square.net.Module.Ai
{
    /// <summary>The Content Designer's studio key and context key (its constants, repeated: this module does not reference it).</summary>
    public static class AiStudio
    {
        public const string Studio = "contentdesigner";
        public const string Post = "content.post";
    }
}
