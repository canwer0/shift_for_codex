using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;

namespace Orbit;

partial class MainWindow
{
    static Brush Ink(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
    static Visibility ShowIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    // A small set of ribbon motifs. Drawings stay sharp at non-integer display scales.
    static ImageSource Ribbon(string light, string mid, string shadow, int angle)
    {
        var group = new DrawingGroup { ClipGeometry = new EllipseGeometry(new Point(24,24),24,24) };
        using (var ctx = group.Open())
        {
            ctx.PushTransform(new RotateTransform(angle,24,24));
            ctx.DrawRectangle(Ink(shadow),null,new Rect(-16,-16,80,80));
            var shades = new[] { shadow, mid, light, mid };
            for (var j=0; j<4; ++j)
            {
                ctx.PushTransform(new TranslateTransform(0, j*12-13));
                var ribbon = new LinearGradientBrush { StartPoint = new Point(.1,.3), EndPoint = new Point(.86,.68) };
                ribbon.GradientStops.Add(new((Color)ColorConverter.ConvertFromString(shades[(j+1)%4]),0));
                ribbon.GradientStops.Add(new((Color)ColorConverter.ConvertFromString(light),.49));
                ribbon.GradientStops.Add(new((Color)ColorConverter.ConvertFromString(j%2==0 ? mid : shadow),1));
                ctx.DrawGeometry(ribbon,null,Geometry.Parse("M-20,27 Q5,-5 25,12 T68,2 V48 H-20 Z"));
                ctx.Pop();
            }
            ctx.Pop();
        }
        group.Freeze();
        return new DrawingImage(group);
    }
    static readonly (string Accent, ImageSource Icon)[] palette =
    [
        ("#6CE3BD",Ribbon("#A3FFE1","#36C6A4","#0B5C57",-40)),
        ("#B5A0FF",Ribbon("#E1D8FF","#9674F5","#423282",24)),
        ("#FFA878",Ribbon("#FFE6AB","#FF955F","#B5413D",-122)),
        ("#7ABBFF",Ribbon("#B9E6FF","#539CFF","#273C93",65)),
        ("#FE93C2",Ribbon("#FFD1E4","#EB679C","#85285F",-76))
    ];
    record MeterView(string Label, int Percent, string Remaining, string Reset, string Color);
    static MeterView? Meter(Quota? q, string color) => q == null ? null :
        new(q.Minutes == 300 ? "5 часов" : q.Label, 100-q.Used, q.Remaining,
            "Сброс " + q.When, q.Used >= 90 ? "#FF897E" : color);

    sealed record Card(Profile Source, Usage Usage, int Index, bool Selected)
    {
        (string Accent, ImageSource Icon) Theme => palette[Index % palette.Length];
        public ImageSource Avatar => Theme.Icon;
        public string Name => Source.Name;
        public string Subtitle => Usage.Email ?? Usage.Description;
        public string StateText => Usage.Description;
        public string Action => Usage.State == State.SignIn ? "Войти" : "Открыть";
        public string Plan => Usage.Plan?.ToUpperInvariant() ?? "";
        public Visibility HasPlan => ShowIf(Plan.Length > 0);
        public Visibility Current => ShowIf(Selected);
        public Brush Surface => Selected
            ? new LinearGradientBrush(Color.FromRgb(26,46,44), Color.FromRgb(23,32,35), 28)
            : Ink("#1A1D24");
        public string Outline => Selected ? "#407769" : "#2D313A";
        public string Presence => Usage.State switch {
            State.Available => "#6CE3BD", State.Exhausted => "#FF897E",
            State.SignIn => "#F7BD73", _ => "#8590A0"
        };
        public MeterView? First => Meter(Usage.Windows?.ElementAtOrDefault(0), Theme.Accent);
        public MeterView? Second => Meter(Usage.Windows?.ElementAtOrDefault(1), Theme.Accent);
        public Visibility HasLimits => ShowIf(First != null);
        public Visibility HasSecond => ShowIf(Second != null);
        public GridLength SecondWidth => Second == null ? new GridLength(0) : new GridLength(1,GridUnitType.Star);
        public GridLength Gap => new(Second == null ? 0 : 26);
        public string? Note => Usage.Error ?? (Usage.Email != null && Usage.State != State.Available ? Usage.Description : null);
        public Visibility HasNote => ShowIf(!string.IsNullOrWhiteSpace(Note));
        public string NoteColor => Usage.State == State.Checking ? "#AAB4C2" : "#FFAF91";
    }

    void Render()
    {
        SingleHint.Text = settings.SingleInstance
            ? "Перезапуск при смене профиля может прервать задачу"
            : "Профили открываются в отдельных окнах";
        Mode.Text = settings.Automatic
            ? "При исчерпании лимита — следующий доступный профиль"
            : "Выбор профиля вручную";
        CountLabel.Text = settings.Profiles.Count.ToString();
        Intro.Visibility = ShowIf(settings.Profiles.Count == 1);
        var next = settings.Profiles.Select((p,i) => new Card(p, readings.GetValueOrDefault(p.Id, pending), i, p.Id == selected)).ToArray();
        // Keep keyboard focus and open menus on unaffected cards when a reading arrives.
        if (Cards.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<Card> collection ||
            collection.Count != next.Length)
            Cards.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<Card>(next);
        else
            for (int i = 0; i < next.Length; i++)
                if (collection[i] != next[i]) collection[i] = next[i];
    }

    void RefreshIcon(bool spinning)
    {
        Spin.BeginAnimation(RotateTransform.AngleProperty, spinning
            ? new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.15)){ RepeatBehavior = RepeatBehavior.Forever }
            : null);
    }
    async void OpenClick(object sender, RoutedEventArgs e) =>
        await Open(((Card)((Button)sender).DataContext).Source);

    void MenuClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var p = ((Card)button.DataContext).Source;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom,
            Background = Ink("#242832"), BorderBrush = Ink("#3A404A"), Foreground = Ink("#EEF1F5"), Padding = new Thickness(4) };
        void Item(string text, Action<Profile> action, string color)
        {
            var template = (ControlTemplate)FindResource("ProfileCommand");
            var item = new MenuItem { Header = text, Foreground = Ink(color), Template = template };
            item.Click += (_,_) => action(p);
            menu.Items.Add(item);
        }
        Item("Переименовать",Rename,"#EEF1F5");
        if (!p.Default) Item("Убрать из списка",Remove,"#FF9E93");
        menu.IsOpen = true;
    }
    void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (Expand == null) return;
        var expanded = WindowState == WindowState.Maximized;
        Layout.Margin = new Thickness(expanded ? 8 : 0);
        Expand.Content = expanded ? "\uE923" : "\uE922";
        Expand.ToolTip = expanded ? "Восстановить" : "Развернуть";
    }
}
