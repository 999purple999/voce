// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Voce.AvaloniaShell;

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "VOCE Studio — Avalonia simulated shell";
        Width = 1080;
        Height = 760;
        MinWidth = 760;
        MinHeight = 560;
        Content = BuildShell();
    }

    private Control BuildShell()
    {
        var root = new DockPanel { Margin = new Thickness(16) };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 0, 0, 12),
        };
        header.Children.Add(new TextBlock
        {
            Text = "VOCE",
            FontSize = 24,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(new TextBlock
        {
            Text = "Prototipo Avalonia · stato simulato",
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Studio", Content = BuildStudioTab() });
        tabs.Items.Add(new TabItem { Header = "Dispositivi", Content = BuildDevicesTab() });
        tabs.Items.Add(new TabItem { Header = "Opzioni", Content = BuildOptionsTab() });
        root.Children.Add(tabs);
        return root;
    }

    private Control BuildStudioTab()
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(4) };

        var status = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#2B1D20")),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "Stato sessione (simulato)", FontSize = 12, Opacity = 0.7 },
                    new TextBlock
                    {
                        [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.Phase)),
                        FontWeight = FontWeight.SemiBold,
                    },
                    new TextBlock
                    {
                        [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.StatusDetail)),
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.8,
                    },
                },
            },
        };
        panel.Children.Add(status);

        var sources = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        sources.Children.Add(BuildSourceTile("Camera", nameof(SimulatedSessionViewModel.CameraEnabled), nameof(SimulatedSessionViewModel.CameraSummary)));
        sources.Children.Add(BuildSourceTile("Schermo", nameof(SimulatedSessionViewModel.ScreenEnabled), nameof(SimulatedSessionViewModel.ScreenSummary)));
        sources.Children.Add(BuildSourceTile("Audio", nameof(SimulatedSessionViewModel.AudioEnabled), nameof(SimulatedSessionViewModel.AudioSummary)));
        panel.Children.Add(sources);

        var meter = new StackPanel { Spacing = 6 };
        meter.Children.Add(new TextBlock
        {
            [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.MeterText)),
        });
        var progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 12,
            [!RangeBase.ValueProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.MeterValue)),
        };
        meter.Children.Add(progress);
        panel.Children.Add(meter);

        var start = new Button
        {
            [!ContentControl.ContentProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.StartStopLabel)),
            [!IsEnabledProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.CanStart)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 44,
        };
        start.Click += (_, _) =>
        {
            if (DataContext is SimulatedSessionViewModel vm) vm.StartStop();
        };
        panel.Children.Add(start);

        panel.Children.Add(new TextBlock
        {
            Text = "Vista simulata: la preview video reale userà il sink PipeWire/FrameBus dietro IPlatformVideoSink.",
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
        });
        return new ScrollViewer { Content = panel };
    }

    private static Control BuildSourceTile(string title, string enabledPath, string summaryPath)
    {
        var check = new CheckBox
        {
            [!ToggleButton.IsCheckedProperty] = new Avalonia.Data.Binding(enabledPath),
            Content = title,
            MinHeight = 44,
        };
        var summary = new TextBlock
        {
            [!TextBlock.TextProperty] = new Avalonia.Data.Binding(summaryPath),
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap,
        };
        return new Border
        {
            Width = 210,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.Parse("#251D20")),
            Child = new StackPanel { Spacing = 6, Children = { check, summary } },
        };
    }

    private Control BuildDevicesTab()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock
        {
            [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.PcName)),
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Dispositivi salvati (simulati) — il pairing reale userà DTLS/DPAPI o Keystore.",
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        var list = new ItemsControl
        {
            [!ItemsControl.ItemsSourceProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.SelectedDevices)),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<SimulatedDevice>((device, _) =>
                new Border
                {
                    Padding = new Thickness(12),
                    Margin = new Thickness(0, 0, 0, 8),
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.Parse("#251D20")),
                    Child = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = device.Name, FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = $"{device.Status} · {(device.Connected ? "connesso" : "non connesso")}", Opacity = 0.72 },
                        },
                    },
                }),
        };
        panel.Children.Add(list);
        panel.Children.Add(new Button
        {
            Content = "Abbina nuovo PC (simulato)",
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        return new ScrollViewer { Content = panel };
    }

    private Control BuildOptionsTab()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock
        {
            Text = "Preset (simulato)",
            FontWeight = FontWeight.SemiBold,
        });
        panel.Children.Add(new ComboBox
        {
            ItemsSource = new[] { "studio_hevc_1080p30", "studio_hevc_1080p60", "studio_hevc_4k30", "screen_1080p60" },
            [!SelectingItemsControl.SelectedItemProperty] = new Avalonia.Data.Binding(nameof(SimulatedSessionViewModel.SelectedPreset)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
        panel.Children.Add(new CheckBox { Content = "Connessione automatica all'avvio", IsChecked = true, MinHeight = 44 });
        panel.Children.Add(new CheckBox { Content = "Riconnessione automatica su caduta", IsChecked = true, MinHeight = 44 });
        panel.Children.Add(new TextBlock
        {
            Text = "Le opzioni reali saranno esposte da Voce.Desktop.Core senza dipendenze WPF/Avalonia.",
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        return new ScrollViewer { Content = panel };
    }
}
