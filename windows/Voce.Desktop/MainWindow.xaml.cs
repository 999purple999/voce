// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using Voce.Desktop.Services;
using Voce.Desktop.ViewModels;
using Voce.Tray;

namespace Voce.Desktop;

public partial class MainWindow : Window
{
    private readonly VoceSessionManager _session = new();
    private readonly MainViewModel _vm;
    private readonly VoceTrayController _tray = new();
    private bool _exiting;
    private bool _exitInProgress;

    private readonly float[] _wfMin = new float[96];
    private readonly float[] _wfMax = new float[96];
    private Line? _wfBaseLine;
    private Rectangle[]? _wfBars;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(_session);
        DataContext = _vm;
        _vm.WaveformTick += RenderWaveform;

        _tray.Initialize(new VoceTrayActions
        {
            OpenWindow = () => Dispatcher.Invoke(() => { Show(); WindowState = WindowState.Normal; Activate(); }),
            ShowQr = () => Dispatcher.Invoke(() =>
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
                if (_vm.HasQrVisible || _vm.HasHotspotError)
                    _vm.IsQrDrawerOpen = true;
                else
                    _vm.CurrentPage = VocePage.Onboarding;
            }),
            StartHotspot = () => Dispatcher.Invoke(() => _vm.GlobalHotspotActionCommand.Execute(null)),
            ToggleMute = () => Dispatcher.Invoke(() => _vm.ToggleMuteCommand.Execute(null)),
            StopSession = () => Dispatcher.Invoke(() => _vm.StopSessionCommand.Execute(null)),
            ExitApp = () => Dispatcher.Invoke(() => _ = RequestExitAsync())
        });

        Closing += (_, e) =>
        {
            if (!_exiting)
            {
                e.Cancel = true;
                Hide();
                string trayNote = _session.ActiveHotspot is not null
                    ? "Hotspot VOCE attivo in background"
                    : "In attesa nella tray";
                _tray.UpdateState(trayNote);
                _tray.ShowBalloonNotice(
                    "VOCE resta attivo nella tray",
                    _session.ActiveHotspot is not null
                        ? "La finestra è stata nascosta ma VOCE e l'hotspot restano attivi. Usa 'Esci da VOCE' per spegnere l'hotspot e chiudere."
                        : "VOCE resta attivo nella tray. Usa 'Esci da VOCE' per chiudere.");
                _session.Log.Info("UI", "MINIMIZED_TRAY", trayNote);
            }
            else
            {
                _vm.WaveformTick -= RenderWaveform;
                _tray.Dispose();
                _vm.Dispose();
            }
        };
    }

    private async Task RequestExitAsync()
    {
        if (_exitInProgress || _exiting) return;
        _exitInProgress = true;
        try
        {
            var res = await _session.StopSessionAsync(alsoStopHotspot: true);
            if (!res.Success && res.HotspotStillRunning)
            {
                var choice = MessageBox.Show(
                    $"Impossibile confermare lo spegnimento dell'hotspot VOCE (stato Windows: {res.FinalHotspotState}).\n{res.Message}\n\n" +
                    "Sì = Riprova spegnimento\nNo = Esci comunque (hotspot resta attivo)\nAnnulla = Resta in VOCE",
                    "Spegnimento hotspot non confermato",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Yes)
                {
                    _exitInProgress = false;
                    await RequestExitAsync();
                    return;
                }
                if (choice == MessageBoxResult.Cancel)
                {
                    _exitInProgress = false;
                    return;
                }
            }

            _exiting = true;
            Close();
        }
        finally
        {
            if (!_exiting) _exitInProgress = false;
        }
    }

    private async void ExitVoce(object sender, RoutedEventArgs e)
    {
        await RequestExitAsync();
    }

    private void RenderWaveform()
    {
        if (!_vm.IsMonitor || MonitorWaveformCanvas is null) return;
        double w = MonitorWaveformCanvas.ActualWidth;
        double h = MonitorWaveformCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        // Prealloca i nodi una volta sola e aggiorna in-place (zero allocazioni UI a 30 Hz!)
        var redBrush = (Brush)FindResource("VoceRedBrush");
        var amberBrush = (Brush)FindResource("VoceAmberBrush");
        if (_wfBars is null || _wfBaseLine is null)
        {
            MonitorWaveformCanvas.Children.Clear();
            _wfBaseLine = new Line
            {
                Stroke = (Brush)FindResource("VoceBorderBrush"),
                StrokeThickness = 2
            };
            MonitorWaveformCanvas.Children.Add(_wfBaseLine);
            _wfBars = new Rectangle[_wfMin.Length];
            for (int i = 0; i < _wfBars.Length; i++)
            {
                var r = new Rectangle { Fill = redBrush, Visibility = Visibility.Hidden };
                _wfBars[i] = r;
                MonitorWaveformCanvas.Children.Add(r);
            }
        }

        double midY = h / 2.0;
        _wfBaseLine.X1 = 0;
        _wfBaseLine.Y1 = midY;
        _wfBaseLine.X2 = w;
        _wfBaseLine.Y2 = midY;

        _session.AudioOutput.WaveformRing.SnapshotColumns(_wfMin.Length, _wfMin, _wfMax);
        double step = w / _wfMin.Length;
        double barW = Math.Max(2, step * 0.72);

        for (int i = 0; i < _wfMin.Length; i++)
        {
            var rect = _wfBars[i];
            float lo = _wfMin[i];
            float hi = _wfMax[i];
            if (Math.Abs(hi - lo) < 0.002f)
            {
                rect.Visibility = Visibility.Hidden;
                continue;
            }
            double top = midY - hi * (h * 0.46);
            double bot = midY - lo * (h * 0.46);
            rect.Width = barW;
            rect.Height = Math.Max(2, bot - top);
            rect.Fill = Math.Max(Math.Abs(lo), Math.Abs(hi)) >= 0.89f ? amberBrush : redBrush;
            System.Windows.Controls.Canvas.SetLeft(rect, i * step);
            System.Windows.Controls.Canvas.SetTop(rect, top);
            rect.Visibility = Visibility.Visible;
        }
    }
}
