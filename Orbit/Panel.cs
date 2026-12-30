using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Orbit;

partial class MainWindow
{
    static Visibility ShowIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    static ResourceDictionary Palette(bool dark) => new()
    {
        Source = new Uri(dark ? "Dark.xaml" : "Light.xaml", UriKind.Relative)
    };

    void UpdateThemeButton()
    {
        DarkMode.IsChecked = settings.DarkTheme;
        Theme.Content = settings.DarkTheme ? "\uE706" : "\uE708";
        var label = settings.DarkTheme ? "Включить светлую тему" : "Включить тёмную тему";
        Theme.ToolTip = label;
        AutomationProperties.SetName(Theme, label);
    }

    void ThemeClick(object sender, RoutedEventArgs e)
    {
        settings.DarkTheme = !settings.DarkTheme;
        Application.Current.Resources.MergedDictionaries[0] = Palette(settings.DarkTheme);
        UpdateThemeButton();
        Save();
    }

    public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
        "Compact", typeof(bool), typeof(MainWindow), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetCompact(DependencyObject element) => (bool)element.GetValue(CompactProperty);

    void LayoutChanged(object sender, SizeChangedEventArgs e)
    {
        Navigation.Width = e.NewSize.Width >= 708 ? 154 : 42;
        Cards.SetValue(CompactProperty, e.NewSize.Width < 540);
    }

    sealed class MeterView(Quota quota)
    {
        public string Label => quota.Minutes == 300 ? "5 часов" : quota.Label;
        public string Remaining => quota.Remaining;
        public string Reset => quota.When is "—" ? "Сброс неизвестен" : "Сброс " + quota.When;
        public string Hint => $"{Label} · осталось {Remaining}. {Reset}";
        public bool Low => quota.Used >= 90;
        public Geometry Arc { get; } = Ring(100 - quota.Used);

        // A full circle has coincident endpoints and cannot be drawn as a single arc.
        static Geometry Ring(int percent)
        {
            const double center = 23, radius = 21.25;
            if (percent <= 0) return Geometry.Empty;
            if (percent >= 100) return new EllipseGeometry(new Point(center,center), radius, radius);
            var angle = Math.Tau * percent / 100;
            var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(new Point(center, center - radius), false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0, percent > 50, SweepDirection.Clockwise, true, true);
            }
            arc.Freeze();
            return arc;
        }
    }

    sealed record Card(Profile Source, Usage Usage, int Index, bool Selected, bool SingleInstance)
    {
        public ImageSource Avatar => Avatars.For(Index);
        public string Name => Source.Name;
        public string Hint => Source.Name + (Source.Default || Source.SharedHistory || Source.SyncLocal
            ? " · общие чаты и проекты" : " · отдельные чаты и проекты");
        public string Subtitle => Usage.Email ?? Usage.Description;
        public string StateText => Usage.Description;
        public bool Checking => Usage.State == State.Checking;
        public bool NeedsSignIn => Usage.State == State.SignIn;
        public string Action => NeedsSignIn ? "Войти" : "Открыть";
        public string OpenHint => $"{Action} · {Name}" + (SingleInstance && !Selected
            ? "\nПри смене профиля Codex перезапустится. Задача может прерваться." : "");
        public string Plan => Usage.Plan is { Length: > 0 } plan ? "  ·  " + char.ToUpperInvariant(plan[0]) + plan[1..] : "";
        public Visibility HasPlan => ShowIf(Plan.Length > 0);
        public Visibility Current => ShowIf(Selected);
        public MeterView? First => Usage.Windows is [var first, ..] ? new(first) : null;
        public MeterView? Second => Usage.Windows is [_, var second, ..] ? new(second) : null;
        public Visibility HasLimits => ShowIf(Usage.Windows is { Length: > 0 });
        public Visibility HasSecond => ShowIf(Usage.Windows is { Length: > 1 });
        public GridLength SecondWidth => Usage.Windows is { Length: > 1 } ? new GridLength(1,GridUnitType.Star) : new GridLength(0);
        public string? Note => Usage.Error ?? (Usage.Email != null && Usage.State != State.Available ? Usage.Description : null);
        public Visibility HasNote => ShowIf(!string.IsNullOrWhiteSpace(Note));
    }

    void Render()
    {
        SingleHint.Text = settings.SingleInstance
            ? "При смене профиля Codex перезапустится. Текущая задача может прерваться."
            : "Каждый профиль открывается в отдельном окне.";
        Mode.Text = settings.Automatic
            ? "Когда лимит закончится, Shift откроет следующий доступный профиль."
            : "Вы выбираете профиль вручную.";
        QuickAuto.ToolTip = Mode.Text + "\n" + SingleHint.Text;
        Add.ToolTip = "Добавить профиль\n" + SingleHint.Text;
        CountLabel.Text = settings.Profiles.Count.ToString();
        Intro.Visibility = ShowIf(settings.Profiles.Count == 1);
        var next = settings.Profiles.Select((p,i) => new Card(p, readings.GetValueOrDefault(p.Id, pending), i, p.Id == selected, settings.SingleInstance)).ToArray();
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
    async void CardClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { DataContext: Card card } button) return;
        if (button.Tag is "Open") await Open(card.Source);
        else if (button.Tag is "Menu") ShowMenu(button, card.Source);
    }

    void ShowMenu(Button button, Profile p)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = button, Placement = PlacementMode.Bottom,
            Style = (Style)FindResource("ProfileMenu")
        };
        void Item(string text, string icon, Action<Profile> action, string color = "Ink")
        {
            var item = new MenuItem
            {
                Header = text, Tag = icon, Foreground = (Brush)FindResource(color),
                Template = (ControlTemplate)FindResource("ProfileCommand")
            };
            item.Click += (_,_) => action(p);
            menu.Items.Add(item);
        }
        Item("Переименовать", "\uE70F", Rename);
        if (!p.Default && !p.SharedHistory)
            Item(p.SyncLocal ? "Отключить синхронизацию" : "Синхронизировать чаты и проекты", "\uE895", ToggleSync);
        if (!p.Default) Item("Убрать из списка", "\uE74D", Remove, "Danger");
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
        AutomationProperties.SetName(Expand, (string)Expand.ToolTip);
    }
}
