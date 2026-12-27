// Copyright (C) 2026 999purple999
// SPDX-License-Identifier: GPL-3.0-or-later
// Additional permission under GNU GPL v3 section 7: see LICENSE-EXCEPTIONS.md

using System.Collections.ObjectModel;
using System.Windows;

namespace Voce.Desktop.Services;

public sealed record DiagnosticLogEntry(
    DateTime Timestamp,
    string Component,
    string Severity,
    string Code,
    string Message)
{
    public string Formatted => $"[{Timestamp:HH:mm:ss}] [{Severity}] [{Component}] {Code}: {Message}";
}

/// <summary>
/// Log strutturato in memoria (nessuna credenziale, password, token o audio personale).
/// </summary>
public sealed class DiagnosticLogService
{
    private const int MaxEntries = 300;
    public ObservableCollection<DiagnosticLogEntry> Entries { get; } = new();

    public void Log(string component, string severity, string code, string message)
    {
        var entry = new DiagnosticLogEntry(DateTime.Now, component, severity, code, message);
        var disp = Application.Current?.Dispatcher;
        if (disp is null || disp.CheckAccess())
        {
            AddEntry(entry);
        }
        else
        {
            disp.BeginInvoke(() => AddEntry(entry));
        }
    }

    public void Info(string component, string code, string message) => Log(component, "INFO", code, message);
    public void Warn(string component, string code, string message) => Log(component, "WARN", code, message);
    public void Error(string component, string code, string message) => Log(component, "ERR", code, message);

    private void AddEntry(DiagnosticLogEntry entry)
    {
        Entries.Insert(0, entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(Entries.Count - 1);
    }

    public void Clear()
    {
        var disp = Application.Current?.Dispatcher;
        if (disp is null || disp.CheckAccess()) Entries.Clear();
        else disp.BeginInvoke(() => Entries.Clear());
    }
}
