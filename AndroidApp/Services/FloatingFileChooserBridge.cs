using Android.Content;
using Android.Webkit;
using March7thHoney.AndroidApp;

namespace March7thHoney.AndroidApp.Services;

/// <summary>
///     Coordinates file-picker requests between the floating overlay <see cref="WebView" /> (which runs inside a
///     <see cref="Android.App.Service" /> and cannot call StartActivityForResult) and
///     <see cref="FloatingFileChooserActivity" />.
/// </summary>
public static class FloatingFileChooserBridge
{
    private static readonly object SyncLock = new();
    private static IValueCallback? _pendingWebCallback;
    private static Action<Android.Net.Uri[]?>? _pendingDirectCallback;

    public static void OpenForWebView(
        Context context,
        IValueCallback? filePathCallback,
        string[]? acceptTypes,
        bool allowMultiple)
    {
        if (filePathCallback == null) return;

        IValueCallback? staleWeb;
        Action<Android.Net.Uri[]?>? staleDirect;
        lock (SyncLock)
        {
            staleWeb = _pendingWebCallback;
            staleDirect = _pendingDirectCallback;
            _pendingWebCallback = filePathCallback;
            _pendingDirectCallback = null;
        }

        // Release any previous request so WebView never locks its <input type="file">.
        InvokeSafe(staleWeb, null);
        staleDirect?.Invoke(null);

        FloatingBrowserService.SetTemporaryHiddenForPicker(true);
        LaunchChooserActivity(context, acceptTypes, allowMultiple, "Select file to import");
    }

    public static void OpenForDirectAction(
        Context context,
        string[]? acceptTypes,
        bool allowMultiple,
        string title,
        Action<Android.Net.Uri[]?> onResult)
    {
        IValueCallback? staleWeb;
        Action<Android.Net.Uri[]?>? staleDirect;
        lock (SyncLock)
        {
            staleWeb = _pendingWebCallback;
            staleDirect = _pendingDirectCallback;
            _pendingWebCallback = null;
            _pendingDirectCallback = onResult;
        }

        InvokeSafe(staleWeb, null);
        staleDirect?.Invoke(null);

        FloatingBrowserService.SetTemporaryHiddenForPicker(true);
        LaunchChooserActivity(context, acceptTypes, allowMultiple, title);
    }

    public static void DeliverResult(Android.Net.Uri[]? uris)
    {
        IValueCallback? webCallback;
        Action<Android.Net.Uri[]?>? directCallback;
        lock (SyncLock)
        {
            webCallback = _pendingWebCallback;
            directCallback = _pendingDirectCallback;
            _pendingWebCallback = null;
            _pendingDirectCallback = null;
        }

        FloatingBrowserService.SetTemporaryHiddenForPicker(false);
        if (webCallback != null)
            InvokeSafe(webCallback, uris);
        directCallback?.Invoke(uris);
    }

    public static void CancelPending()
    {
        DeliverResult(null);
    }

    private static void LaunchChooserActivity(
        Context context,
        string[]? acceptTypes,
        bool allowMultiple,
        string title)
    {
        try
        {
            var intent = new Intent(context, typeof(FloatingFileChooserActivity));
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.NoAnimation);
            if (acceptTypes is { Length: > 0 })
                intent.PutExtra(FloatingFileChooserActivity.ExtraAcceptTypes, acceptTypes);
            intent.PutExtra(FloatingFileChooserActivity.ExtraAllowMultiple, allowMultiple);
            intent.PutExtra(FloatingFileChooserActivity.ExtraTitle, title);
            context.StartActivity(intent);
        }
        catch
        {
            CancelPending();
        }
    }

    private static void InvokeSafe(IValueCallback? callback, Android.Net.Uri[]? value)
    {
        if (callback == null) return;
        try
        {
            callback.OnReceiveValue(value);
        }
        catch
        {
            // Ignore callbacks from a destroyed WebView.
        }
    }
}
