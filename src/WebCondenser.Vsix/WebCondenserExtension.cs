using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Extensibility;

namespace WebCondenser.Vsix;

[VisualStudioContribution]
internal sealed class WebCondenserExtension : Extension
{
    public override ExtensionConfiguration ExtensionConfiguration => new()
    {
        Metadata = new(
            id: "WebCondenser.0d1d41cb-2ab9-4046-a745-97eeaa6d3cdc",
            version: this.ExtensionAssemblyVersion,
            publisherName: "Jason Moore",
            displayName: "WebCondenser",
            description: "Alpha (early access). Compiles Sass and JSX, then bundles and minifies JavaScript and CSS, from bundleconfig.json, compilerconfig.json or webcondenser.json.")
        {
            DotnetTargetVersions = [DotnetTarget.Custom("net10.0")],
            Icon = "icon.png",
            License = "LICENSE.txt",
            MoreInfo = "https://github.com/failwyn/WebCondenser",
            Preview = true,
            PreviewImage = "preview.png",
            Tags = ["bundler", "css", "esbuild", "javascript", "jsx", "minifier", "sass", "scss"],
        },

        // Loaded with the solution so that file changes are seen from the start.
        LoadedWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
    };

    protected override void InitializeServices(IServiceCollection serviceCollection)
    {
        base.InitializeServices(serviceCollection);
        serviceCollection.AddSingleton<OutputLog>();
        serviceCollection.AddSingleton<ILog>(services => services.GetRequiredService<OutputLog>());
        serviceCollection.AddSingleton<IUserPrompt, ShellPrompt>();
        serviceCollection.AddSingleton<ISolutionInfo, SolutionQuery>();
        serviceCollection.AddSingleton<IProjectPackages, ProjectPackages>();
        serviceCollection.AddSingleton<IErrorList, ErrorList>();
        serviceCollection.AddSingleton<ProblemList>();
        serviceCollection.AddSingleton<CompileOnBuildSwitch>();
        serviceCollection.AddSingleton<DownloadConsent>();
        serviceCollection.AddSingleton<OutputGuard>();
        serviceCollection.AddSingleton<ProjectBuilder>();
        serviceCollection.AddSingleton<SolutionWatcher>();
        serviceCollection.AddSingleton<Settings.EngineVersions>();
    }

    protected override async Task OnInitializedAsync(VisualStudioExtensibility extensibility, CancellationToken cancellationToken)
    {
        await base.OnInitializedAsync(extensibility, cancellationToken);
        this.ServiceProvider.GetRequiredService<SolutionWatcher>().Start();
    }
}