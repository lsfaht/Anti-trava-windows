using System.ComponentModel;
using System.Diagnostics;
using KeepAwake.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;
using KeepAwakeViewModel = Orbit.Application.KeepAwakeViewModel;
using Microsoft.UI.Windowing;
using WinRT.Interop;
using Orbit.Application;

namespace Orbit.App;

public sealed partial class MainWindow : Window
{
    private readonly KeepAwakeViewModel _keepAwake;
    private TextBlock? _presentationStatusText, _keepAwakeMessageText;
    private Button? _presentationToggleButton;
    private readonly IntPtr _windowHandle;
    private readonly System.Windows.Forms.NotifyIcon _trayIcon;
    private readonly System.Windows.Forms.ContextMenuStrip _trayMenu;
    private readonly System.Windows.Forms.ToolStripMenuItem _trayOpen, _trayPresentation, _trayExit;
    private readonly System.Drawing.Icon _trayImage;
    private readonly DiagnosticJournal _journal;
    private readonly OrbitLifetime _lifetime;
    private WindowsSessionObserver? _sessionObserver;
    private readonly DispatcherTimer _heartbeat = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _trayDisposed;

    public MainWindow(DiagnosticJournal journal, IExecutionStateApi? executionApi = null, Func<PresentationModeRequest>? presentationFactory = null)
    {
        _journal = journal;
        InitializeComponent();
        Title = "Orbit";
        _keepAwake = new KeepAwakeViewModel(executionApi ?? new WindowsExecutionStateApi(), presentationFactory ?? (() => new PresentationModeRequest(new WindowsPresentationPowerApi())));
        _lifetime = new OrbitLifetime(_keepAwake, journal);
        _keepAwake.DiagnosticEvent += (name, error) =>
        {
            UpdateSnapshot();
            if (error is null) _journal.Record(name, _lifetime.Snapshot);
            else _journal.RecordException(name, error, _lifetime.Snapshot);
        };
        _windowHandle = WindowNative.GetWindowHandle(this);
        var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_windowHandle));
        appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Orbit.ico"));
        appWindow.Closing += (_, args) =>
        {
            if (_lifetime.ExitRequested) return;
            args.Cancel = true;
            HideToTray();
        };
        appWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange && IsIconic(_windowHandle)) HideToTray();
        };
        _keepAwake.PropertyChanged += KeepAwake_PropertyChanged;
        _trayMenu = new System.Windows.Forms.ContextMenuStrip();
        _trayOpen = new System.Windows.Forms.ToolStripMenuItem("Abrir Orbit", null, (_, _) => RestoreFromTray());
        _trayPresentation = new System.Windows.Forms.ToolStripMenuItem("Ativar modo de apresentação", null, (_, _) => { _keepAwake.TogglePresentation(); SyncTrayMenu(); });
        _trayExit = new System.Windows.Forms.ToolStripMenuItem("Sair", null, (_, _) => ExitApplication());
        _trayMenu.Items.AddRange([_trayOpen, new System.Windows.Forms.ToolStripSeparator(), _trayPresentation, new System.Windows.Forms.ToolStripSeparator(), _trayExit]);
        using (var iconStream = typeof(MainWindow).Assembly.GetManifestResourceStream("Orbit.App.Assets.Orbit.ico") ?? throw new InvalidOperationException("Recurso do ícone Orbit ausente."))
            _trayImage = new System.Drawing.Icon(iconStream);
        _trayIcon = new System.Windows.Forms.NotifyIcon { Icon = _trayImage, Text = "Orbit — Inativo", ContextMenuStrip = _trayMenu, Visible = true };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        var panel = new StackPanel { Spacing = 18, Padding = new Thickness(28), MaxWidth = 640 };
        panel.Children.Add(Heading("Orbit", 30));
        panel.Children.Add(Heading("Modo de apresentação", 22));
        _presentationStatusText = Body(""); panel.Children.Add(_presentationStatusText);
        _presentationToggleButton = ActionButton("", (_, _) => _keepAwake.TogglePresentation());
        panel.Children.Add(_presentationToggleButton);
        panel.Children.Add(Body("Ativado automaticamente ao iniciar. Fechar a janela mantém o Orbit na bandeja. Use Sair para encerrar."));
        _keepAwakeMessageText = Body(""); panel.Children.Add(_keepAwakeMessageText);
        panel.Children.Add(Body("Solicita sistema e tela ligados. Políticas corporativas ainda podem bloquear a sessão."));
        panel.Children.Add(ActionButton("Sair", (_, _) => ExitApplication(), true));
        ContentFrame.Content = Scroll(panel);
        appWindow.Resize(new Windows.Graphics.SizeInt32(620, 500));
        Closed += (_, _) =>
        {
            _heartbeat.Stop();
            _keepAwake.PropertyChanged -= KeepAwake_PropertyChanged;
            var succeeded = true;
            foreach (var cleanup in new Action[] { () => _sessionObserver?.Dispose(), DisposeTray })
                try { cleanup(); } catch (Exception ex) { succeeded = false; _journal.RecordException("host_cleanup_error", ex, _lifetime.Snapshot); }
            _lifetime.Finish(succeeded);
            UpdateSnapshot();
        };
        try
        {
            _sessionObserver = new WindowsSessionObserver(observed =>
            {
                _lifetime.Observe(observed);
                UpdateSnapshot();
            }, (name, error) => _journal.RecordException(name, error, _lifetime.Snapshot));
            _journal.Record("observer_started", _lifetime.Snapshot, $"SessionNotifications={_sessionObserver.SessionNotificationsAvailable}; PowerNotifications={_sessionObserver.PowerNotificationsAvailable}");
        }
        catch (Exception ex) { _journal.RecordException("observer_unavailable", ex, _lifetime.Snapshot); }
        _heartbeat.Tick += (_, _) => { UpdateSnapshot(); _journal.Heartbeat(_lifetime.Snapshot); };
        _heartbeat.Start();
        UpdateSnapshot();
        _keepAwake.TogglePresentation();
        Log("Orbit iniciado com solicitação de apresentação automática.");
    }

    private void KeepAwake_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_presentationStatusText is not null) _presentationStatusText.Text = "Estado: " + _keepAwake.PresentationStatus;
        if (_keepAwakeMessageText is not null) _keepAwakeMessageText.Text = _keepAwake.Message;
        if (_presentationToggleButton is not null) _presentationToggleButton.Content = _keepAwake.PresentationLabel;
        SyncTrayMenu();
        UpdateSnapshot();
    }
    private void SyncTrayMenu()
    {
        if (_trayDisposed) return;
        _trayPresentation.Text = _keepAwake.IsPresentationActive ? "Desativar modo de apresentação" : "Ativar modo de apresentação";
        _trayIcon.Text = "Orbit — " + (_keepAwake.IsActive || _keepAwake.IsPresentationActive ? "Pedidos registrados (estado interno)" : "Sem pedidos");
    }
    internal void RestoreFromTray()
    {
        if (_trayDisposed) return;
        ShowWindow(_windowHandle, 9); Activate();
        if (IsWindowVisible(_windowHandle) && !IsIconic(_windowHandle)) _lifetime.Restore();
        else _journal.Record("window_restore_unconfirmed", _lifetime.Snapshot);
        UpdateSnapshot();
    }
    private void HideToTray()
    {
        if (_trayDisposed) return;
        _trayIcon.Visible = true; ShowWindow(_windowHandle, 0);
        if (!IsWindowVisible(_windowHandle)) _lifetime.Hide();
        else _journal.Record("window_hide_unconfirmed", _lifetime.Snapshot);
        UpdateSnapshot();
    }
    private void ExitApplication()
    {
        if (_lifetime.ExitRequested) return;
        _lifetime.RequestExit();
        Close();
    }
    private void DisposeTray()
    {
        if (_trayDisposed) return;
        _trayDisposed = true; _trayIcon.Visible = false; _trayIcon.Dispose(); _trayMenu.Dispose(); _trayImage.Dispose();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    private StackPanel PageStack() => new() { Spacing = 18, MaxWidth = 1120, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 8, 0, 24) };
    private ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private Border Card(UIElement? child = null) => new() { Child = child, Background = Brush("OrbitSurfaceBrush"), CornerRadius = new CornerRadius(16), Padding = new Thickness(20), BorderBrush = Brush("OrbitSurfaceAltBrush"), BorderThickness = new Thickness(1) };
    private TextBlock Heading(string text, double size = 34) => new() { Text = text, FontSize = size, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("OrbitTextBrush"), TextWrapping = TextWrapping.Wrap };
    private TextBlock Body(string text) => new() { Text = text, FontSize = 15, Foreground = Brush("OrbitMutedBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 900 };
    private TextBlock Eyebrow(string text) => new() { Text = text, FontSize = 12, CharacterSpacing = 130, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Brush("OrbitAccentBrush"), TextWrapping = TextWrapping.Wrap };
    private Button ActionButton(string text, RoutedEventHandler clicked, bool secondary = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(18, 11, 18, 11), MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Left, Background = secondary ? Brush("OrbitSurfaceAltBrush") : Brush("OrbitAccentBrush"), Foreground = Brush(secondary ? "OrbitTextBrush" : "OrbitBackgroundBrush") };
        button.Click += clicked; return button;
    }
    private Brush Brush(string key) => (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
    private void UpdateSnapshot()
    {
        App.LatestSnapshot = _lifetime.Snapshot;
    }
    private void Log(string message)
    {
        _journal.Record("application_event", _lifetime.Snapshot, message);
    }
}
