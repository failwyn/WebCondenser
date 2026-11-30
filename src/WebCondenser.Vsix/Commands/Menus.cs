using System;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace WebCondenser.Vsix.Commands;

internal static class Menus
{
    // Groups of Visual Studio's own menus (vsshlids.h).
    public static readonly Guid Shell = new Guid("d309f791-903f-11d0-9efc-00a0c911004f");
    public const uint ItemContextGroup = 0x0209;
    public const uint ProjectContextGroup = 0x0206;
    public const uint SolutionContextGroup = 0x0219;
    public const uint BuildMenuGroup = 0x0280;

    // The top of the Extensions menu, where the menus of other extensions are.
    public const uint ExtensionMenusGroup = 0x6001;

    public const string NoConfigMessage = "There is no bundleconfig.json, compilerconfig.json or webcondenser.json for the selected item.";

    // The flyout on files and projects in Solution Explorer.
    [VisualStudioContribution]
    public static MenuConfiguration WebCondenserMenu => new("WebCondenser")
    {
        Placements = new[]
        {
            CommandPlacement.VsctParent(Shell, ItemContextGroup, priority: 0x0800),
            CommandPlacement.VsctParent(Shell, ProjectContextGroup, priority: 0x0800),
        },
        Children = new[]
        {
            MenuChild.Command<UpdateCommand>(),
            MenuChild.Command<RebuildCommand>(),
            MenuChild.Command<CleanCommand>(),
            MenuChild.Separator,
            MenuChild.Command<AddCompileCommand>(),
            MenuChild.Command<AddBundleCommand>(),
            MenuChild.Command<ImportCommand>(),
            MenuChild.Separator,
            MenuChild.Command<CompileOnBuildCommand>(),
            MenuChild.Command<SettingsCommand>(),
        },
    };

    // The menu under Extensions, beside those of other extensions.
    [VisualStudioContribution]
    public static MenuConfiguration ExtensionsMenu => new("WebCondenser")
    {
        Placements = new[]
        {
            CommandPlacement.VsctParent(Shell, ExtensionMenusGroup, priority: 0x0800),
        },
        Children = new[]
        {
            MenuChild.Command<UpdateAllCommand>(),
            MenuChild.Separator,
            MenuChild.Command<UpdateCommand>(),
            MenuChild.Command<RebuildCommand>(),
            MenuChild.Command<CleanCommand>(),
            MenuChild.Separator,
            MenuChild.Command<AddCompileCommand>(),
            MenuChild.Command<AddBundleCommand>(),
            MenuChild.Command<ImportCommand>(),
            MenuChild.Separator,
            MenuChild.Command<CompileOnBuildCommand>(),
            MenuChild.Command<SettingsCommand>(),
        },
    };
}