using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Widget;

namespace AniMeido.Mobile;

[Activity(Exported = true, Label = "存入 AniMeido 档案馆", ExcludeFromRecents = true)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "image/*")]
public sealed class ShareImageActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var send = Intent;
        if (send == null) { Finish(); return; }
        var uri = AndroidX.Core.Content.IntentCompat.GetParcelableExtra(send, Intent.ExtraStream!, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) as Android.Net.Uri
            ?? (send.ClipData is { ItemCount: > 0 } clip ? clip.GetItemAt(0)?.Uri : null);
        if (send?.Action != Intent.ActionSend || send.Type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true
            || uri?.Scheme != "content") { Finish(); return; }
        var confirm = new AlertDialog.Builder(this);
        confirm.SetTitle("将图片存入档案馆？");
        confirm.SetMessage("保存到本机后，可在档案馆中关联作品。");
        confirm.SetNegativeButton("取消", (_, _) => Finish());
        confirm.SetPositiveButton("保存", async (_, _) => await SaveAsync(uri));
        confirm.SetOnCancelListener(new CloseOnCancel(this));
        confirm.Show();
    }

    private sealed class CloseOnCancel(Activity activity) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => activity.Finish();
    }

    private async Task SaveAsync(Android.Net.Uri source)
    {
        try
        {
            var root = FilesDir!.AbsolutePath;
            var resolver = ContentResolver!;
            var temp = System.IO.Path.Combine(CacheDir!.AbsolutePath, Guid.NewGuid().ToString("N"));
            await Task.Run(async () =>
            {
                try
                {
                    using (var input = resolver.OpenInputStream(source) ?? throw new IOException())
                    using (var file = File.Create(temp))
                        await MobileLibrary.CopyLimitedAsync(input, file, 32L << 20);
                    using var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
                    BitmapFactory.DecodeFile(temp, bounds)?.Dispose();
                    if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0 || (long)bounds.OutWidth * bounds.OutHeight > 16000000)
                        throw new InvalidDataException();
                    using var bitmap = BitmapFactory.DecodeFile(temp) ?? throw new InvalidDataException();
                    using var png = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite);
                    if (!bitmap.Compress(Bitmap.CompressFormat.Png!, 100, png)) throw new IOException();
                    png.Position = 0;
                    var library = await MobileLibrary.OpenAsync(new MobilePaths(root));
                    await library.SaveSharedPngAsync(png, bitmap.Width, bitmap.Height);
                }
                finally { File.Delete(temp); }
            });
            Toast.MakeText(this, "已存入档案馆", ToastLength.Short)?.Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
            or Java.Lang.RuntimeException or Java.IO.IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Toast.MakeText(this, "未保存。请选择可读取的图片（最多 32 MB、1600 万像素）。", ToastLength.Long)?.Show();
        }
        finally { Finish(); }
    }
}
