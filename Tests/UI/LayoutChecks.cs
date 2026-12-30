#if STUDIO_PROBE
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;

namespace OCStudio;

sealed partial class StudioWindow
{
    // Render our own WinUI tree when testing off-screen. Never capture unlock fields or codes.
    async Task CheckLayout(string label,int delay,bool popup=false,FrameworkElement? content=null)
    {
        if(!Program.Probe||!Program.View.Contains("layout-")||
            Environment.GetEnvironmentVariable("OC_TRACE") is not {Length:>0} trace)return;
        try
        {
            await Task.Delay(delay,lifetime.Token);
            if(closed)return;
            var scope=content??(popup?VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .Select(p=>p.Child).OfType<FrameworkElement>().Where(c=>c.IsLoaded&&FindControls<Button>(c).Any())
                .OrderByDescending(c=>c.ActualWidth*c.ActualHeight).FirstOrDefault():root);
            if(scope==null||!scope.IsLoaded)throw new InvalidOperationException("No loaded visual.");
            if(FindControls<PasswordBox>(scope).Any()||FindControls<TextBlock>(scope).Any(t=>
                t.Text.Length is 11 or 55&&t.Text.All(c=>char.IsAsciiDigit(c)||c=='-')||t.Text.Contains("保存恢复密钥")))return;
            if(scope==root&&VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .Any(p=>FindControls<PasswordBox>(p.Child).Any()))return;
            if(File.Exists(trace+"."+label+".png"))return;
            var result=new RenderTargetBitmap();
            await result.RenderAsync(scope);
            var pixels=await result.GetPixelsAsync();
            CryptographicBuffer.CopyToByteArray(pixels,out byte[] bytes);
            using var output=File.Open(trace+"."+label+".png",FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var target=output.AsRandomAccessStream();
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,target);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,
                (uint)result.PixelWidth,(uint)result.PixelHeight,96,96,bytes);
            await encoder.FlushAsync();
            Program.Trace($"LAYOUT {label} {result.PixelWidth}x{result.PixelHeight}");
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Program.Trace("LAYOUT FAILED "+label+" "+ex.Message);}
    }
}
#endif
