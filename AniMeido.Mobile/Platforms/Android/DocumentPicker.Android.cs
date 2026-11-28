using Android.App;
using Android.Content;

namespace AniMeido.Mobile;

public sealed partial class MainActivity
{
    private TaskCompletionSource<Android.Net.Uri?>? _document;
    internal async Task<Android.Net.Uri?> PickBackupAsync(bool create)
    {
        if (_document != null) throw new InvalidOperationException();
        var pending = _document = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var intent = new Intent(create ? Intent.ActionCreateDocument : Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("application/zip");
            if (create) intent.PutExtra(Intent.ExtraTitle, $"AniMeido-{DateTime.Now:yyyyMMdd-HHmm}.zip");
            StartActivityForResult(intent, 739);
            return await pending.Task;
        }
        finally { _document = null; }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == 739)
            _document?.TrySetResult(resultCode == Result.Ok && data?.Data?.Scheme == "content" ? data.Data : null);
    }
}
