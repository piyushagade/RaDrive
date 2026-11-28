using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RaDrive.Services;

public sealed class ToastController
{
    private readonly InfoBar _infoBar;
    private CancellationTokenSource? _cts;

    public ToastController(InfoBar infoBar)
    {
        _infoBar = infoBar;
        _infoBar.Closed += (_, _) => CancelPending();
    }

    public void Show(
        string title,
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        string? actionLabel = null,
        Action? onAction = null)
    {
        CancelPending();

        _infoBar.Title = title;
        _infoBar.Message = message;
        _infoBar.Severity = severity;

        if (!string.IsNullOrWhiteSpace(actionLabel) && onAction is not null)
        {
            var btn = new Button { Content = actionLabel };
            btn.Click += (_, _) =>
            {
                _infoBar.IsOpen = false;
                CancelPending();
                onAction();
            };
            _infoBar.ActionButton = btn;
        }
        else
        {
            _infoBar.ActionButton = null;
        }

        _infoBar.IsOpen = true;

        var durationMs = !string.IsNullOrWhiteSpace(actionLabel) && onAction is not null ? 10_000 : 5_000;
        var cts = new CancellationTokenSource();
        _cts = cts;

        _ = AutoDismissAsync(durationMs, cts.Token);
    }

    private async Task AutoDismissAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayMs, token);
            if (!token.IsCancellationRequested)
            {
                _infoBar.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        _infoBar.IsOpen = false;
                    }
                });
            }
        }
        catch (TaskCanceledException)
        {
            // Superseded or manually dismissed
        }
    }

    private void CancelPending()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }
    }
}
