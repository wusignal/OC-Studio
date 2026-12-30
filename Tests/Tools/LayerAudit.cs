using OCStudio.Core;
using System.Diagnostics;

internal static class LayerAudit
{
    internal static void Check(string folder)
    {
        using var db=new LibraryDatabase(LibraryDatabase.PathAt(folder),LibraryProtection.Unlock(LibraryDatabase.Inspect(folder).Header));
        var library=new Archive(folder,db);
        int i=0;
        foreach(var file in library.Templates)
        {
            var watch=Stopwatch.StartNew();
            using var input=file.OpenCurrent();
            var doc=Psd.ReadLayers(input);
            string keys=string.Join(",",doc.Items.Select(l=>l.Blend).Distinct());
            var codecs=string.Join(',',doc.Items.SelectMany(l=>l.Channels).Select(c=>c.Compression).Distinct());
            using var canvas=new Psd.LayerCanvas(doc,540);
            var hidden=doc.Items.Where(x=>!x.Visible).Select(x=>x.Id).ToHashSet();
            var image=canvas.Render(input,hidden,null);
            int drawn=0;
            foreach(var visible in doc.Items.Where(l=>!l.IsGroup&&l.Drawable))
            {
                var one=canvas.Render(input,hidden,visible.Id);
                if(one.Bgra.AsSpan().ContainsAnyExcept((byte)0))drawn++;
                Array.Clear(one.Bgra);
            }
            var composite=Psd.Preview(input,540);
            double error=image.Bgra.Zip(composite.Bgra,(a,b)=>Math.Abs(a-b)).Average();
            var delta=new double[4];var means=new double[2];int white=0,opaque=0;
            for(int p=0;p<image.Bgra.Length;p+=4)
            {
                for(int c=0;c<4;c++)delta[c]+=Math.Abs(image.Bgra[p+c]-composite.Bgra[p+c]);
                means[0]+=image.Bgra[p+3];means[1]+=composite.Bgra[p+3];
                if(composite.Bgra[p+3]==255)opaque++;
                if(composite.Bgra[p]==255&&composite.Bgra[p+1]==255&&composite.Bgra[p+2]==255)white++;
            }
            int pixels=image.Width*image.Height;
            string stats=$"alpha={means[0]/pixels:F0}/{means[1]/pixels:F0} diff={delta[3]/pixels:F1} white={(100*white)/pixels}% clips={doc.Items.Count(x=>x.Clipped)} hidden={hidden.Count}";
            Array.Clear(image.Bgra);Array.Clear(composite.Bgra);
            Console.WriteLine($"{++i}: {doc.Width}x{doc.Height} {doc.Depth}/{doc.Mode} {doc.Items.Length} layers error={error:F1} {stats} {watch.ElapsedMilliseconds}ms");
        }
    }
}
