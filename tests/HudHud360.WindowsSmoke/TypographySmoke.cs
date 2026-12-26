using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HudHud360.App.Infrastructure;
using static HudHud360.WindowsSmoke.Wpf;

namespace HudHud360.WindowsSmoke;

/// <summary>Real WPF layout pass, not a DOM or a string-length estimate. Runs on the smoke host's STA.</summary>
internal static class TypographySmoke
{
    private const string Sample = "مُرَاجَعَةُ ثَبَاتِ النُّصُوصِ • اليمن ١٢٣ — HudHud 360 / 2026-12-20";
    private static readonly HashSet<string> Findings = [];
    private static readonly string? Output = Environment.GetEnvironmentVariable("HUDHUD_UI_RESULTS");
    private static string _mode = "";
    private sealed class Errors : System.Diagnostics.TraceListener
    {
        public override void Write(string? message) { if (!string.IsNullOrWhiteSpace(message)) Findings.Add(_mode + " | Binding: " + message); }
        public override void WriteLine(string? message) => Write(message);
    }
    public static void TraceBindings()
    {
        var source = System.Diagnostics.PresentationTraceSources.DataBindingSource;
        source.Switch.Level = System.Diagnostics.SourceLevels.Error;
        source.Listeners.Add(new Errors());
    }

    public static void Probe(ThemeService theme)
    {
        if (!string.IsNullOrWhiteSpace(Output)) Directory.CreateDirectory(Output);
        var input = new TextBox(); Hint.SetText(input,Sample);
        var multi = new TextBox { AcceptsReturn=true, Text=Sample+"\n"+Sample, MaxHeight=120 };
        var action = Ui.Btn(Sample,()=>{});
        var choices = new ComboBox { ItemsSource=new[]{Sample}, SelectedIndex=0 };
        var pass = new PasswordBox { Password="UI-probe" };
        var date = new DatePicker { SelectedDate=new DateTime(2026,12,20) };
        var table = new DataGrid { IsReadOnly=true, AutoGenerateColumns=false, ItemsSource=new[]{new { Name=Sample }} };
        table.Columns.Add(new DataGridTextColumn {Header=Sample, Width=205, Binding=new System.Windows.Data.Binding("Name")});
        var panel = Ui.Col(Ui.Card(Ui.Col(Ui.Text(Sample,16,true),Ui.Text(Sample,13,muted:true))),
            input, multi, pass, choices, date, action, new CheckBox{Content=Sample}, new RadioButton{Content=Sample},table);
        var window = new HhWindow("Typography probe",400,760) { ShowInTaskbar=false,
            Content=new ScrollViewer{Content=panel,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled} };
        try
        {
            window.Show();
            foreach (bool dark in new[]{true,false}) foreach(bool high in new[]{false,true})
            foreach (var flow in new[]{FlowDirection.RightToLeft, FlowDirection.LeftToRight})
            {
                theme.ApplyPlatform(dark,high);
                window.FlowDirection=flow;
                window.Width=high ? 320 : 404;
                _mode=$"{(dark?"dark":"light")}-{(high?"high":"normal")}-{flow}";
                input.Clear(); Pump(); window.UpdateLayout();
                var hint = input.Template.FindName("hint",input) as TextBlock;
                Check(hint?.Visibility==Visibility.Visible,"placeholder not shown");
                input.Text=Sample; Pump(); window.UpdateLayout();
                Check(hint?.Visibility==Visibility.Collapsed,"placeholder overlaps text");
                Check(input.VerticalContentAlignment==VerticalAlignment.Center && multi.VerticalContentAlignment==VerticalAlignment.Top,"input alignment");
                Check(panel.FlowDirection==flow,"reading order");
                Check(action.ActualHeight>=action.MinHeight && input.ActualHeight>=input.MinHeight,"minimum control size");
                Check(double.IsNaN(table.RowHeight) && Visuals<DataGridRow>(table).Any(r=>r.ActualHeight>table.MinRowHeight),"wrapped grid row did not expand");
                Check(Visuals<DataGridColumnHeader>(table).Any(h=>h.ActualHeight>table.MinRowHeight),"wrapped column header did not expand");
                Check(Visuals<TextBlock>(action).Any(t=>t.Text==Sample && t.TextWrapping==TextWrapping.Wrap) || Visuals<AccessText>(action).Any(t=>t.TextWrapping==TextWrapping.Wrap),"button did not wrap");
                var previous=0d;
                foreach(FrameworkElement item in panel.Children)
                {
                    var bounds = item.TransformToAncestor(panel).TransformBounds(new Rect(item.RenderSize));
                    Check(bounds.Top>=previous-1,"overlapping controls: "+item.GetType().Name);
                    previous=bounds.Bottom;
                }
                Inspect(panel,"probe");
            }
        }
        finally { window.Close(); theme.ApplyPlatform(true); }
    }

    private static void Check(bool valid,string what)
    {
        if (!valid) Findings.Add(_mode+" | "+what);
    }

    public static void Inspect(FrameworkElement view,string section)
    {
        if(section!="probe") _mode=$"{section}-{view.TryFindResource("Hh.Bg")}-{Window.GetWindow(view)?.Width}";
        Console.WriteLine("Layout: " + _mode);
        foreach(var t in Visuals<TextBlock>(view).Where(t=>t.IsVisible && t.ActualWidth>0 && !string.IsNullOrWhiteSpace(t.Text)))
        {
            // Measure a separate label, retaining glyphs, direction, actual font and available width.
            // Do not perturb the live measure pass, and skip rich inline trees.
            if(t.Inlines.Count>1 || t.Inlines.FirstInline is not System.Windows.Documents.Run) continue;
            var probe = new TextBlock { Text=t.Text, TextWrapping=t.TextWrapping, FontSize=t.FontSize, FontFamily=t.FontFamily,
                FontWeight=t.FontWeight, FontStyle=t.FontStyle, FontStretch=t.FontStretch, FlowDirection=t.FlowDirection,
                Padding=t.Padding, Language=t.Language, UseLayoutRounding=t.UseLayoutRounding };
            TextOptions.SetTextFormattingMode(probe,TextOptions.GetTextFormattingMode(t));
            probe.Measure(new Size(t.ActualWidth+1,double.PositiveInfinity));
            Check(t.ActualHeight+2>=probe.DesiredSize.Height,$"{section}: too short ({t.ActualHeight:F1}/{probe.DesiredSize.Height:F1}) {t.Text[..Math.Min(64,t.Text.Length)]}");
            Check(t.TextTrimming==TextTrimming.None,$"{section}: trimmed text");
        }
        if(string.IsNullOrWhiteSpace(Output) || view.ActualWidth<=0 || view.ActualHeight<=0) return;
        var shot=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,PixelFormats.Pbgra32);
        shot.Render(view);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(shot));
        using var stream=File.Create(Path.Combine(Output,_mode.Replace('#','_')+".png")); png.Save(stream);
    }

    public static void Finish()
    {
        if(!string.IsNullOrWhiteSpace(Output)) File.WriteAllLines(Path.Combine(Output,"layout-failures.txt"), Findings);
        Require(Findings.Count==0,string.Join(Environment.NewLine,Findings));
    }
}
