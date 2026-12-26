namespace HudHud360.Domain.Ui;

public enum NavTargetType { Screen, Report, Form, Tasks, Notifications, Search, Audit, Group }
public enum NavPosition { Right, Left, Top }

public sealed class NavItem
{
    public string Id { get; set; } = Ids.New();
    public string Title { get; set; } = "";
    public string? Icon { get; set; }
    public string? OpenMode { get; set; }
    public NavTargetType TargetType { get; set; } = NavTargetType.Screen;
    public string? TargetId { get; set; }
    public string? VisibleWhen { get; set; }
    public bool Hidden { get; set; }
    public List<NavItem> Children { get; set; } = [];
    public IEnumerable<NavItem> SelfAndDescendants() => new[] { this }.Concat(Children.SelectMany(c => c.SelfAndDescendants()));
    public override string ToString() => Title;
}

public sealed class NavigationSettings
{
    public NavPosition Position { get; set; } = NavPosition.Right;
    public bool Collapsed { get; set; }
    public bool ShowBreadcrumbs { get; set; } = true;
    public bool UseTabs { get; set; } = true;
    public double SidebarWidth { get; set; } = 240;
}

public sealed class ThemeDef
{
    public string Name { get; set; } = "هدهد الفحمي";
    public bool IsDark { get; set; } = true;
    // HudHud 360 dark/gold identity (WCAG 2.2 AA verified by ContrastTests)
    public string Primary { get; set; } = "#F5A623";
    public string Accent { get; set; } = "#FFB83D";
    public string Background { get; set; } = "#0C0E12";
    public string Surface { get; set; } = "#16181D";
    public string Text { get; set; } = "#F5F5F5";
    public string MutedText { get; set; } = "#A7A9AD";
    public string Border { get; set; } = "#454A55";
    /// <summary>Optional fine-tuning; when null the colour is derived from the ones above (and contrast-corrected).</summary>
    public string? InputBackground { get; set; }
    public string? FocusBackground { get; set; }
    public string? SelectionBackground { get; set; }
    public string? SelectionText { get; set; }
    public string? DisabledBackground { get; set; }
    public string? DisabledText { get; set; }
    public string? InputBorder { get; set; }
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 14;
    public double CornerRadius { get; set; } = 8;
    public double Spacing { get; set; } = 8;
    public bool Shadows { get; set; } = true;

    public static ThemeDef Light() => new()
    {
        Name = "هدهد الفاتح", IsDark = false, Primary = "#B08A1E", Accent = "#C9A227", Background = "#F4F4F5", Surface = "#FFFFFF",
        Text = "#1E1F22", MutedText = "#5F6368", Border = "#D9DBDF"
    };
    public ThemeDef Clone() => (ThemeDef)MemberwiseClone();
}
