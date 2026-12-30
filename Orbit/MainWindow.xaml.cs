using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Orbit;

partial class MainWindow : Window
{
    readonly Settings settings;
    readonly bool preview;
    readonly Forms.NotifyIcon tray;
    readonly CancellationTokenSource stop = new();
    CancellationTokenSource polling = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(60) };
    readonly DispatcherTimer loginTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<Guid,DateTime> awaitingLogin = [];
    readonly HashSet<Guid> reading = [];
    readonly Dictionary<Guid,Usage> readings = [];
    readonly HashSet<Guid> notified = [];
    Dictionary<Guid,int> knownWindows = [];
    Desktop? desktop;
    bool busy;
    bool refreshAfterShow;
    bool closing;
    Guid? selected;
    static readonly Usage pending = new(State.Checking);

    internal MainWindow(Settings data, bool preview = false)
    {
        settings = data;
        this.preview = preview;
        var resources = Application.Current.Resources.MergedDictionaries;
        resources.Add(Palette(settings.DarkTheme));
        resources.Add(new ResourceDictionary { Source = new Uri("Controls.xaml", UriKind.Relative) });
        InitializeComponent();
        if (settings.Profiles.Count < 3) Height = 490;
        if (!preview) Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        UpdateThemeButton();
        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
        Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(48,48));
        tray = new Forms.NotifyIcon { Icon = icon, Text = "Shift · Профили Codex", Visible = !preview };
        tray.MouseClick += (_,e) => { if (e.Button == Forms.MouseButtons.Left) Reveal(); };
        tray.BalloonTipClicked += (_,_) => Reveal();
        tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("Открыть Shift", null, (_,_) => Reveal());
        tray.ContextMenuStrip.Items.Add("Обновить лимиты", null, async (_,_) => await Refresh());
        tray.ContextMenuStrip.Items.Add("Выйти из Shift", null, (_,_) => Quit());
        Closing += (_,e) => { if (!closing) { e.Cancel = true; Hide(); } };
        Application.Current.Exit += (_,_) =>
        {
            closing = true;
            if (!preview) ProfileWindows.RestoreAll();
            stop.Cancel();
            polling.Cancel();
            tray.Dispose();
        };
        Auto.IsChecked = settings.Automatic;
        Single.IsChecked = settings.SingleInstance;
        if (preview)
        {
            selected = Guid.Empty;
            var samples = new[] { ("alex@example.org",19,3), ("work@example.org",0,18), ("studio@example.org",36,6) };
            for (var i=0; i<settings.Profiles.Count; i++)
            {
                var (email,a,b) = samples[i % samples.Length];
                readings[settings.Profiles[i].Id] = new(State.Available,email,"plus",
                    [new(a,300,1797381780+i*4200),new(b,10080,1797950580-i*68340)]);
            }
            if (settings.Profiles.Count > 3)
            {
                readings[Guid.Empty] = new(State.Available, "a.very.long.email.address.for.testing@example.org", "plus",
                    [new(96,300,1797381780), new(57,10080,1797950580)]);
                readings[settings.Profiles[1].Id] = new(State.SignIn);
                readings[settings.Profiles[2].Id] = new(State.Exhausted, "studio@example.org", "plus", [new(100,300,1797381780)]);
            }
            Status.Text = "Демонстрационные данные";
        }
        timer.Tick += async (_,_) => await Refresh();
        loginTimer.Tick += (_,_) =>
        {
            CheckSignIns();
            if (closing || !Add.IsEnabled || knownWindows.Count == 0) return;
            var foreground = Desktop.Foreground();
            if (!knownWindows.ContainsValue(foreground) || foreground == 0) return;
            var current = knownWindows.First(x => x.Value == foreground).Key;
            if (selected == current) return;
            selected = current;
            Render();
        };
        Render();
    }
    public void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (settings.SingleInstance && timer.IsEnabled)
        {
            if (busy) refreshAfterShow = true;
            else _ = Refresh();
        }
    }
    void Quit()
    {
        if (!Add.IsEnabled) { Notify("Дождитесь завершения переключения профиля."); return; }
        closing = true;
        timer.Stop();
        loginTimer.Stop();
        stop.Cancel();
        Application.Current.Shutdown();
    }
    void Notify(string text)
    {
        Status.Text = text;
        if (!IsVisible || !IsActive) tray.ShowBalloonTip(5000, "Shift", text, Forms.ToolTipIcon.Info);
    }
    public async void Start()
    {
        timer.Start();
        loginTimer.Start();
        ProfileWindows.RestoreAll();
        await Refresh();
    }
    void CheckSignIns()
    {
        if (closing || desktop == null || !Add.IsEnabled || awaitingLogin.Count == 0) return;
        foreach (var profile in settings.Profiles.ToArray())
        {
            if (!awaitingLogin.TryGetValue(profile.Id, out var stamp) || reading.Contains(profile.Id)) continue;
            // Only check the modification timestamp. Codex owns the session contents.
            if (profile.SessionStamp() != stamp) _ = UpdateProfile(profile, desktop.Cli);
        }
    }
    async Task UpdateProfile(Profile profile, string cli)
    {
        var id = profile.Id;
        if (closing || !Add.IsEnabled || !reading.Add(id)) return;
        var token = polling.Token;
        try
        {
            var before = profile.SessionStamp();
            var value = await Reader.Read(cli, profile, token, account =>
            {
                if (closing || !settings.Profiles.Any(p => p.Id == id)) return;
                awaitingLogin.Remove(id);
                var previous = readings.GetValueOrDefault(id);
                if (previous?.Email != null && previous.Email == account.Email) return;
                readings[id] = account;
                if (previous?.State == State.SignIn) Status.Text = $"Вход в «{profile.Name}» выполнен.";
                Render();
            });
            if (closing || token.IsCancellationRequested || !settings.Profiles.Any(p => p.Id == id)) return;
            if (value.State == State.SignIn) awaitingLogin[id] = before;
            else awaitingLogin.Remove(id);
            readings[id] = value;
            if (value.State == State.Available || value.State == State.SignIn) notified.Remove(id);
            Render();
        }
        finally { reading.Remove(id); }
    }
    async Task Refresh()
    {
        if (busy || closing || !Add.IsEnabled) return;
        busy = true;
        Reload.IsEnabled = false;
        RefreshIcon(true);
        Status.Text = "Проверяю лимиты…";
        try
        {
            if (desktop == null || !File.Exists(desktop.Cli)) desktop = await Desktop.Find();
            var profiles = settings.Profiles.ToArray();
            var windows = await desktop.Windows(profiles);
            knownWindows = windows;
            var foreground = Desktop.Foreground();
            var current = profiles.FirstOrDefault(p => windows.GetValueOrDefault(p.Id) == foreground && foreground != 0);
            if (Add.IsEnabled)
            {
                if (current != null) selected = current.Id;
                else if (windows.Count == 1) selected = windows.Keys.First();
                else if (selected != null && !windows.ContainsKey(selected.Value)) selected = null;
            }
            // In the tray, avoid polling inactive profiles unless we need to select one.
            bool activeOnly = settings.SingleInstance && !IsVisible;
            var poll = activeOnly ? profiles.Where(p => windows.ContainsKey(p.Id)).ToArray() : profiles;
            using var gate = new SemaphoreSlim(2);
            await Task.WhenAll(poll.Select(async p => {
                await gate.WaitAsync(stop.Token);
                try { await UpdateProfile(p, desktop.Cli); }
                finally { gate.Release(); }
            }));
            if (!Add.IsEnabled || closing) return;
            Status.Text = $"Обновлено в {DateTime.Now:HH:mm}";
            if (current != null && settings.Profiles.Contains(current) && foreground == Desktop.Foreground() &&
                readings.GetValueOrDefault(current.Id)?.State == State.Exhausted && !notified.Contains(current.Id))
            {
                if (activeOnly && settings.Automatic)
                    foreach (var candidate in profiles.Except(poll))
                        await UpdateProfile(candidate, desktop.Cli);
                if (closing || foreground != Desktop.Foreground() || !Add.IsEnabled) return;
                var target = Selection.Next(settings, current, readings);
                if (target != null)
                {
                    notified.Add(current.Id);
                    await Open(target, foreground);
                }
                else if (notified.Add(current.Id))
                    Notify($"«{current.Name}» — лимит исчерпан. Проверьте время сброса.");
            }
        }
        catch (OperationCanceledException) { Status.Text = "Проверка прервана."; }
        catch (Exception ex) { desktop = null; Status.Text = "Не удалось проверить Codex. " + ex.GetBaseException().Message; }
        finally
        {
            busy = false;
            Reload.IsEnabled = true;
            RefreshIcon(false);
            Render();
            if (IsVisible && refreshAfterShow && !closing)
            {
                refreshAfterShow = false;
                _ = Refresh();
            }
        }
    }
    async Task Open(Profile p, int? expected = null)
    {
        if (!Add.IsEnabled || closing) return;
        bool automatic = expected.HasValue;
        Add.IsEnabled = Single.IsEnabled = Cards.IsEnabled = false;
        try
        {
            // A helper app-server opens the same databases as the desktop.
            // Drain in-flight readers before closing the old profile.
            polling.Cancel();
            while (reading.Count != 0) await Task.Delay(25,stop.Token);
            polling.Dispose();
            polling = new();
            if (desktop == null || !File.Exists(desktop.Cli)) desktop = await Desktop.Find();
            var windows = await desktop.Windows(settings.Profiles);
            if (expected != null && (!settings.Automatic || expected != Desktop.Foreground())) return;
            var previous = windows.Count == 1 ? windows.Keys.First() : settings.LastSharedProfile;
            var prior = settings.Profiles.FirstOrDefault(x => x.Id == previous);
            WindowPosition? placement = null;
            bool singleSource = windows.Count == 1;
            var participants = settings.Profiles.ToArray();
            bool sync = participants.Any(LocalHistory.Participates) &&
                (p.Default || p.SyncLocal || prior?.SyncLocal == true);
            if (!windows.ContainsKey(p.Id)) ProjectSidebar.Validate(p);
            if (settings.SingleInstance && sync && !windows.ContainsKey(p.Id))
                await Task.Run(() => LocalHistory.Validate(participants));
            if (settings.SingleInstance && windows.Keys.Any(key => key != p.Id))
            {
                Status.Text = "Завершаю предыдущий экземпляр Codex…";
                if (singleSource) placement = desktop.Capture(windows.Values.First());
                if (expected.HasValue && windows.Count != 1)
                {
                    Notify("Запущено несколько профилей. Выберите нужный вручную.");
                    return;
                }
                if (!await desktop.LeaveOnly(participants, p.Id, stop.Token, expected: expected, snapshot: windows))
                {
                    Notify("Codex не закрылся. Проверьте запрос на выход или нажмите Ctrl+Q в Codex и повторите.");
                    return;
                }
                expected = null;
                if (closing || windows.Keys.Any(key => key != p.Id)) return;
                selected = null;
            }
            if (settings.SingleInstance && windows.Count == 0 && !closing)
            {
                bool initial = sync && participants.Any(x => LocalHistory.Participates(x) && !x.SyncReady);
                Status.Text = initial ? "Создаю резервную копию и объединяю чаты. Первый перенос дольше обычного…" :
                    "Обновляю чаты и проекты…";
                var backup = Path.Combine(Settings.Root,"Backups","sync-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                await Task.Run(() =>
                {
                    ProjectSidebar.Transfer(prior,p);
                    if (sync) LocalHistory.Transfer(participants,prior,p,backup);
                    if (singleSource && prior != null) WindowPosition.Seed(prior.Home,p.Home);
                });
                if (initial)
                {
                    for (int i=0; i<settings.Profiles.Count; i++)
                        if (LocalHistory.Participates(settings.Profiles[i]))
                            settings.Profiles[i] = settings.Profiles[i] with { SyncReady = true };
                    Save();
                    if ((await desktop.Windows(settings.Profiles)).Count != 0)
                    {
                        Notify("За время переноса открылось окно Codex. Выберите профиль ещё раз.");
                        return;
                    }
                }
                if (closing) return;
            }
            Status.Text = $"Открываю «{p.Name}»…";
            bool ok = await desktop.Open(p, windows.GetValueOrDefault(p.Id), expected, placement: placement);
            if (closing) return;
            knownWindows = await desktop.Windows(settings.Profiles);
            if (knownWindows.Count == 1) selected = knownWindows.Keys.First();
            if (settings.SingleInstance && knownWindows.Count == 1 && selected == p.Id &&
                (p.Default || p.SharedHistory || p.SyncLocal) && settings.LastSharedProfile != p.Id)
            {
                settings.LastSharedProfile = p.Id;
                Save();
            }
            if (ok)
            {
                selected = p.Id;
                if (automatic) Notify($"Лимит исчерпан. Открыт профиль «{p.Name}».");
                else Status.Text = $"Открыт профиль «{p.Name}».";
            }
            else Notify($"Выберите окно «{p.Name}» на панели задач или откройте профиль вручную.");
        }
        catch (Exception ex) { Notify("Не удалось открыть Codex. " + ex.Message); desktop = null; }
        finally { Add.IsEnabled = Single.IsEnabled = Cards.IsEnabled = true; Render(); }
    }
    bool Save()
    {
        if (preview) return true;
        try { settings.Save(); return true; }
        catch (Exception ex) { Status.Text = "Настройки не сохранены. " + ex.Message; return false; }
    }
    async void AddClick(object sender, RoutedEventArgs e)
    {
        int i = 2;
        while (settings.Profiles.Any(p => p.Name == $"Профиль {i}")) i++;
        var profile = new Profile(Guid.NewGuid(), $"Профиль {i}");
        settings.Profiles.Add(profile);
        if (!Save()) { settings.Profiles.Remove(profile); return; }
        readings[profile.Id] = new(State.SignIn);
        awaitingLogin[profile.Id] = profile.SessionStamp();
        notified.Clear();
        Render();
        await Open(profile);
    }
    void AutoClick(object sender, RoutedEventArgs e)
    {
        settings.Automatic = Auto.IsChecked == true;
        notified.Clear();
        Save();
        Render();
    }
    void SingleClick(object sender, RoutedEventArgs e)
    {
        settings.SingleInstance = Single.IsChecked == true;
        if (Save()) Status.Text = settings.SingleInstance
            ? "При выборе профиля остальные экземпляры закроются."
            : "Можно запускать несколько профилей одновременно.";
        Render();
    }
    void HideClick(object sender, RoutedEventArgs e) => Hide();
    async void RefreshClick(object sender, RoutedEventArgs e) => await Refresh();

    void ToggleSync(Profile p)
    {
        int i = settings.Profiles.IndexOf(p);
        if (i < 0 || !Add.IsEnabled || p.Default || p.SharedHistory) return;
        if (!p.SyncLocal && new ProfileDialog(this, "Подключить синхронизацию?", "Подключить",
            "Локальные чаты и проекты этого профиля станут доступны основному и другим подключённым профилям. " +
            "При продолжении чата его контекст может быть отправлен с другого аккаунта. Уже перенесённые копии останутся после отключения.").ShowDialog() != true) return;
        settings.Profiles[i] = p with { SyncLocal = !p.SyncLocal, SyncReady = false };
        if (!Save()) settings.Profiles[i] = p;
        else Status.Text = p.SyncLocal ? "Синхронизация отключена. Копии сохранены." :
            "Чаты и проекты объединятся при следующей смене профиля в режиме одного экземпляра.";
        Render();
    }

    void Rename(Profile p)
    {
        var name = new ProfileDialog(this, "Имя профиля", "Сохранить").EditName(p.Name);
        if (name == null) return;
        int i = settings.Profiles.IndexOf(p);
        if (i < 0) return;
        settings.Profiles[i] = p with { Name = name };
        if (!Save()) settings.Profiles[i] = p;
        Render();
    }
    void Remove(Profile p)
    {
        if (knownWindows.ContainsKey(p.Id))
        {
            Status.Text = "Сначала закройте этот профиль через Ctrl+Q в Codex и обновите панель.";
            _ = Refresh();
            return;
        }
        if (new ProfileDialog(this, $"Убрать «{p.Name}» из Shift?", "Убрать",
            $"Сначала выйдите из аккаунта в его окне Codex, если хотите завершить сеанс. Данные останутся в папке:\n{p.Directory}",
            destructive: true).ShowDialog() != true) return;
        int i = settings.Profiles.IndexOf(p);
        settings.Profiles.Remove(p);
        if (!Save()) settings.Profiles.Insert(i,p);
        else _ = Refresh();
        readings.Remove(p.Id);
        awaitingLogin.Remove(p.Id);
        Render();
    }
}
