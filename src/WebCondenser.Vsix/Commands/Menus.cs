using System;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

internal static class Menus
{
    // Visual Studio's own right-click menus in Solution Explorer (vsshlids.h).
    public static readonly Guid Shell = new Guid("d309f791-903f-11d0-9efc-00a0c911004f");
    public const uint ItemContextMenu = 0x0430;
    public const uint WebItemContextMenu = 0x0472;
    public const uint ProjectContextMenu = 0x0402;
    public const uint SolutionContextMenu = 0x0413;

    // The top of the Extensions menu, where the menus of other extensions are.
    public const uint ExtensionMenusGroup = 0x6001;

    public const string NoConfigMessage = "There is no bundleconfig.json, compilerconfig.json or webcondenser.json for the selected item.";

    public const string NoProjectMessage =
        "No project in this solution has a webcondenser.json. A project with only bundleconfig.json or compilerconfig.json is left to other tools; " +
        "\"Import into webcondenser.json\" on either file moves it here.";

    // The flyout on files and projects: what acts on the selected item.
    [VisualStudioContribution]
    public static MenuConfiguration WebCondenserMenu => new("WebCondenser")
    {
        Children =
        [
            MenuChild.Command<UpdateCommand>(),
            MenuChild.Command<RebuildCommand>(),
            MenuChild.Command<CleanCommand>(),
            MenuChild.Separator,
            MenuChild.Command<AddCompileCommand>(),
            MenuChild.Command<AddBundleCommand>(),
            MenuChild.Command<ImportCommand>(),

            // One of these two is always shown, so the group is never empty between its two lines.
            MenuChild.Command<EnableCompileOnBuildCommand>(),
            MenuChild.Command<DisableCompileOnBuildCommand>(),
            MenuChild.Separator,
            MenuChild.Command<SettingsCommand>(),
        ],
    };

    // A group of its own below the first one, so separator lines set the flyout apart.
    [VisualStudioContribution]
    public static CommandGroupConfiguration ItemGroup => new(
        GroupPlacement.VsctParent(Shell, ItemContextMenu, priority: 0x0180),
        GroupPlacement.VsctParent(Shell, WebItemContextMenu, priority: 0x0180),
        GroupPlacement.VsctParent(Shell, ProjectContextMenu, priority: 0x0104))
    {
        Children = [GroupChild.Menu(WebCondenserMenu)],
    };

    // The menu under Extensions and on the solution: what acts on every project.
    [VisualStudioContribution]
    public static MenuConfiguration SolutionMenu => new("WebCondenser")
    {
        Placements =
        [
            CommandPlacement.VsctParent(Shell, ExtensionMenusGroup, priority: 0x0800),
        ],
        Children =
        [
            MenuChild.Command<UpdateAllCommand>(),
            MenuChild.Command<RebuildAllCommand>(),
            MenuChild.Command<CleanAllCommand>(),
            MenuChild.Separator,
            MenuChild.Command<SettingsCommand>(),
        ],
    };

    [VisualStudioContribution]
    public static CommandGroupConfiguration SolutionGroup => new(GroupPlacement.VsctParent(Shell, SolutionContextMenu, priority: 0x0108))
    {
        Children = [GroupChild.Menu(SolutionMenu)],
    };
}
