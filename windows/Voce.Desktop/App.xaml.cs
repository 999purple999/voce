// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Windows;

namespace Voce.Desktop;

/// <summary>
/// Applicazione WPF con controllo di istanza singola per utente:
/// evita la contesa sulla porta UDP 48720 e su SharedCameraFrameBus.
/// Se un'altra istanza è già attiva, la porta in primo piano e chiude il duplicato.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\Voce_Desktop_SingleInstance_v1";
    private const string ActivateEventName = @"Local\Voce_Desktop_Activate_v1";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _activateCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool createdNew;
        try
        {
            _instanceMutex = new Mutex(true, MutexName, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            createdNew = true;
        }

        if (!createdNew)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ActivateEventName);
                evt.Set();
            }
            catch
            {
                // L'altra istanza potrebbe essere in fase di chiusura o avvio
            }
            Shutdown(0);
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateCts = new CancellationTokenSource();
        var ct = _activateCts.Token;
        _ = Task.Run(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                if (_activateEvent.WaitOne(250))
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        var win = MainWindow;
                        if (win is null) return;
                        if (!win.IsVisible) win.Show();
                        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                        win.Activate();
                        win.Topmost = true;
                        win.Topmost = false;
                        win.Focus();
                    });
                }
            }
        }, ct);

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateCts?.Cancel();
        _activateCts?.Dispose();
        _activateEvent?.Dispose();
        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _instanceMutex.Dispose();
        }
        base.OnExit(e);
    }
}
