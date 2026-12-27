// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Windows;
using System.Windows.Controls;
using Hardcodet.Wpf.TaskbarNotification;

namespace Voce.Tray;

public sealed class VoceTrayActions
{
    public Action? OpenWindow { get; init; }
    public Action? ShowQr { get; init; }
    public Action? StartHotspot { get; init; }
    public Action? ToggleMute { get; init; }
    public Action? StopSession { get; init; }
    public Action? ExitApp { get; init; }
}

/// <summary>
/// Gestione tray Windows singola istanza con menu italiano completo (Sezione I.4).
/// </summary>
public sealed class VoceTrayController : IDisposable
{
    private const string SingleInstanceMutexName = @"Local\VoceDesktopSingleInstance_v1";
    private Mutex? _instanceMutex;
    private TaskbarIcon? _trayIcon;
    private bool _ownsMutex;

    public bool TryAcquireSingleInstance()
    {
        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        _ownsMutex = createdNew;
        return createdNew;
    }

    public void Initialize(VoceTrayActions actions, string initialTooltip = "Voce • In attesa")
    {
        var menu = new ContextMenu();
        menu.Items.Add(MakeItem("Apri Voce", () => actions.OpenWindow?.Invoke()));
        menu.Items.Add(MakeItem("Mostra QR", () => actions.ShowQr?.Invoke()));
        menu.Items.Add(MakeItem("Avvia hotspot", () => actions.StartHotspot?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Muto / Riattiva audio", () => actions.ToggleMute?.Invoke()));
        menu.Items.Add(MakeItem("Termina sessione", () => actions.StopSession?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Esci", () => actions.ExitApp?.Invoke()));

        _trayIcon = new TaskbarIcon
        {
            ToolTipText = initialTooltip,
            ContextMenu = menu
        };
        _trayIcon.TrayMouseDoubleClick += (_, _) => actions.OpenWindow?.Invoke();
    }

    public void UpdateState(string stateLabelIt)
    {
        if (_trayIcon != null)
        {
            _trayIcon.ToolTipText = $"Voce • {stateLabelIt}";
        }
    }

    public void ShowBalloonNotice(string title, string message)
    {
        try
        {
            _trayIcon?.ShowBalloonTip(title, message, BalloonIcon.Info);
        }
        catch
        {
        }
    }

    private static MenuItem MakeItem(string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        return item;
    }

    public void Dispose()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
        if (_ownsMutex && _instanceMutex != null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _ownsMutex = false;
        }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
    }
}
