using Avalonia;
using Avalonia.Controls;

namespace v2rayN.Desktop.Common;

/// <summary>Brand only About; Avalonia continues to own macOS system commands.</summary>
internal static class TermitusApplicationMenu
{
    public static void Install()
    {
        if (!OperatingSystem.IsMacOS() || Application.Current is not { } app)
            return;

        var menu = NativeMenu.GetMenu(app);
        if (menu == null)
        {
            menu = new NativeMenu();
            NativeMenu.SetMenu(app, menu);
        }
        // The pinned Avalonia native exporter may already have populated Services,
        // Hide and Quit. Preserve those exact items instead of replacing its menu.
        for (var i = 0; i < menu.Items.Count; i++)
        {
            if (menu.Items[i] is not NativeMenuItem item)
                continue;
            if (item.Header == "About TER")
                return;
            if (item.Header != "About Avalonia")
                continue;
            menu.Items.RemoveAt(i);
            menu.Items.Insert(i, CreateAbout());
            return;
        }
        menu.Items.Insert(0, CreateAbout());
    }

    private static NativeMenuItem CreateAbout()
    {
        var about = new NativeMenuItem("About TER");
        about.Click += (_, _) => TermitusTray.OpenMainWindow("settings");
        return about;
    }
}
