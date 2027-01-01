using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using March7thHoney.AndroidApp.Services;

namespace March7thHoney.AndroidApp;

/// <summary>
///     Translucent trampoline Activity allowing <see cref="FloatingBrowserService" />'s overlay WebView
///     to open Android's system document picker and return selected files cleanly.
/// </summary>
[Activity(
    Label = "Import File",
    Exported = false,
    Theme = "@android:style/Theme.Translucent.NoTitleBar",
    ExcludeFromRecents = true,
    NoHistory = false,
    TaskAffinity = "",
    LaunchMode = LaunchMode.SingleInstance,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class FloatingFileChooserActivity : Activity
{
    public const string ExtraAcceptTypes = "accept_types";
    public const string ExtraAllowMultiple = "allow_multiple";
    public const string ExtraTitle = "title";

    private const int RequestPickFile = 7101;
    private bool _resultDelivered;
    private bool _pickerLaunched;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (savedInstanceState == null)
            LaunchPicker(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent == null) return;
        _resultDelivered = false;
        _pickerLaunched = false;
        LaunchPicker(intent);
    }

    private void LaunchPicker(Intent? sourceIntent)
    {
        if (_pickerLaunched) return;
        _pickerLaunched = true;

        var acceptTypes = sourceIntent?.GetStringArrayExtra(ExtraAcceptTypes);
        var allowMultiple = sourceIntent?.GetBooleanExtra(ExtraAllowMultiple, false) ?? false;
        var title = sourceIntent?.GetStringExtra(ExtraTitle) ?? "Select file to import";
        var mimeTypes = FloatingBrowserBookmarks.BuildAcceptMimeTypes(acceptTypes);

        try
        {
            var picker = new Intent(Intent.ActionOpenDocument);
            picker.AddCategory(Intent.CategoryOpenable);
            picker.SetType("*/*");
            if (mimeTypes.Length > 0)
                picker.PutExtra(Intent.ExtraMimeTypes, mimeTypes);
            picker.PutExtra(Intent.ExtraAllowMultiple, allowMultiple);
            picker.AddFlags(ActivityFlags.GrantReadUriPermission);
            StartActivityForResult(Intent.CreateChooser(picker, title), RequestPickFile);
        }
        catch
        {
            try
            {
                var fallback = new Intent(Intent.ActionGetContent);
                fallback.AddCategory(Intent.CategoryOpenable);
                fallback.SetType("*/*");
                fallback.PutExtra(Intent.ExtraAllowMultiple, allowMultiple);
                StartActivityForResult(Intent.CreateChooser(fallback, title), RequestPickFile);
            }
            catch
            {
                FinishWithResult(null);
            }
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != RequestPickFile) return;

        Android.Net.Uri[]? uris = null;
        if (resultCode == Result.Ok && data != null)
        {
            if (data.ClipData is { ItemCount: > 0 } clipData)
            {
                var list = new List<Android.Net.Uri>(clipData.ItemCount);
                for (var i = 0; i < clipData.ItemCount; i++)
                {
                    var uri = clipData.GetItemAt(i)?.Uri;
                    if (uri != null) list.Add(uri);
                }
                if (list.Count > 0) uris = [.. list];
            }
            else if (data.Data != null)
            {
                uris = [data.Data];
            }
        }

        FinishWithResult(uris);
    }

    private void FinishWithResult(Android.Net.Uri[]? uris)
    {
        if (!_resultDelivered)
        {
            _resultDelivered = true;
            FloatingFileChooserBridge.DeliverResult(uris);
        }
        Finish();
        DisableTransition();
    }

    protected override void OnDestroy()
    {
        if (!_resultDelivered && IsFinishing)
        {
            _resultDelivered = true;
            FloatingFileChooserBridge.CancelPending();
        }
        base.OnDestroy();
    }

    private void DisableTransition()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            OverrideActivityTransition(OverrideTransition.Close, 0, 0);
        }
        else
        {
#pragma warning disable CA1422
            OverridePendingTransition(0, 0);
#pragma warning restore CA1422
        }
    }
}
