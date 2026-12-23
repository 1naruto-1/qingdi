using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;

namespace QingDi;

sealed class Pdf {
    readonly Stream file;
    readonly List<long> offsets=[0,0];
    public int Pages {get;private set;}
    public Pdf(Stream file){this.file=file;Text("%PDF-1.4\n");}
    void Text(string s)=>file.Write(Encoding.ASCII.GetBytes(s));
    void Begin(int id){offsets[id-1]=file.Position;Text($"{id} 0 obj\n");}
    int Next(){offsets.Add(0);return offsets.Count;}

    public void Add(byte[] jpeg) {
        var frame=BitmapDecoder.Create(new MemoryStream(jpeg),BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        double scale=842.0/int.Max(frame.PixelWidth,frame.PixelHeight);
        string w=(frame.PixelWidth*scale).ToString("F2",CultureInfo.InvariantCulture),h=(frame.PixelHeight*scale).ToString("F2",CultureInfo.InvariantCulture);
        string draw=$"q {w} 0 0 {h} 0 0 cm /I Do Q";
        int page=Next(),content=Next(),image=Next();
        Begin(page);Text($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {w} {h}]/Contents {content} 0 R/Resources<</XObject<</I {image} 0 R>>>>>>\nendobj\n");
        Begin(content);Text($"<</Length {draw.Length}>>\nstream\n{draw}\nendstream\nendobj\n");
        Begin(image);Text($"<</Type/XObject/Subtype/Image/Width {frame.PixelWidth}/Height {frame.PixelHeight}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length {jpeg.Length}>>\nstream\n");
        file.Write(jpeg);
        Text("\nendstream\nendobj\n");
        Pages++;
    }

    public void Finish() {
        Begin(1);Text("<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        Begin(2);Text($"<</Type/Pages/Count {Pages}/Kids[{string.Join(' ',Enumerable.Range(0,Pages).Select(n=>$"{3+3*n} 0 R"))}]>>\nendobj\n");
        long xref=file.Position;
        Text($"xref\n0 {offsets.Count+1}\n0000000000 65535 f \n{string.Concat(offsets.Select(x=>$"{x:D10} 00000 n \n"))}trailer\n<</Size {offsets.Count+1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
    }
}
