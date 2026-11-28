using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PluginUiTest;

/// <summary>
/// The pictures of --png (pure: no Dalamud type, linked in tests/PluginUiTest.Tests): the file name of a part, the rectangle to keep
/// (the drawn vertices' bounds, clamped to the frame), the crop and a minimal PNG writer (RGBA, 8 bits, filter 0 on each row, from the PNG
/// specification).
/// </summary>
public static class Pictures
{
    /// <summary>A file name for a part's key: letters, digits, '-' and '_' kept, the rest '_', at most 60 of them, then 8 hex of the key's
    /// SHA-256 so two keys never share a file ("window:Main###main" → "window_Main_main-1a2b3c4d.png").</summary>
    public static string FileName(string key)
    {
        var text=new StringBuilder();
        foreach(var c in key)
        {
            var kept=char.IsAsciiLetterOrDigit(c) || c is '-' or '_';
            if(kept)text.Append(c);
            else if(text.Length>0 && text[^1]!='_')text.Append('_');
        }
        var name=text.ToString().Trim('_');
        if(name.Length>60)name=name[..60].TrimEnd('_');
        if(name.Length==0)name="part";
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8].ToLowerInvariant();
        return $"{name}-{hash}.png";
    }

    /// <summary>The whole pixels of the bounds (minX, minY, maxX, maxY, in frame pixels) inside a width x height frame, a margin added;
    /// null when nothing was drawn or nothing is inside the frame.</summary>
    public static (int X,int Y,int W,int H)? Crop(float minX,float minY,float maxX,float maxY,int width,int height,int margin=2)
    {
        if(!(maxX>minX) || !(maxY>minY) || float.IsNaN(minX) || float.IsNaN(minY))return null;
        var x0=Math.Clamp((int)Math.Floor(minX)-margin,0,width);var y0=Math.Clamp((int)Math.Floor(minY)-margin,0,height);
        var x1=Math.Clamp((int)Math.Ceiling(maxX)+margin,0,width);var y1=Math.Clamp((int)Math.Ceiling(maxY)+margin,0,height);
        return x1>x0 && y1>y0 ? (x0,y0,x1-x0,y1-y0) : null;
    }

    /// <summary>The rectangle of an RGBA frame (rows top first, width pixels each).</summary>
    public static byte[] Cut(byte[] rgba,int width,(int X,int Y,int W,int H) part)
    {
        var output=new byte[part.W*part.H*4];
        for(var y=0;y<part.H;y++)Buffer.BlockCopy(rgba,((part.Y+y)*width+part.X)*4,output,y*part.W*4,part.W*4);
        return output;
    }

    /// <summary>True when every pixel has the same colour (a picture with nothing drawn on it).</summary>
    public static bool Plain(byte[] rgba)
    {
        for(var i=4;i<rgba.Length;i+=4)
            if(rgba[i]!=rgba[0] || rgba[i+1]!=rgba[1] || rgba[i+2]!=rgba[2] || rgba[i+3]!=rgba[3])return false;
        return true;
    }

    /// <summary>The PNG file of an RGBA picture, alpha set opaque (a capture's alpha is the back buffer's, not the window's).</summary>
    public static byte[] Png(int width,int height,byte[] rgba)
    {
        using var file=new MemoryStream();
        file.Write([0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A]);
        var header=new byte[13];
        Big(header,0,(uint)width);Big(header,4,(uint)height);header[8]=8;header[9]=6;
        Chunk(file,"IHDR",header);
        using var raw=new MemoryStream();
        using(var z=new ZLibStream(raw,CompressionLevel.Optimal,true))
        {
            var row=new byte[width*4];
            for(var y=0;y<height;y++)
            {
                Buffer.BlockCopy(rgba,y*width*4,row,0,row.Length);
                for(var a=3;a<row.Length;a+=4)row[a]=255;
                z.WriteByte(0);z.Write(row);
            }
        }
        Chunk(file,"IDAT",raw.ToArray());
        Chunk(file,"IEND",[]);
        return file.ToArray();
    }

    private static void Chunk(Stream stream,string type,byte[] data)
    {
        var length=new byte[4];Big(length,0,(uint)data.Length);stream.Write(length);
        var body=new byte[4+data.Length];Encoding.ASCII.GetBytes(type,0,4,body,0);data.CopyTo(body,4);
        stream.Write(body);
        var crc=new byte[4];Big(crc,0,Crc(body));stream.Write(crc);
    }

    private static void Big(byte[] target,int at,uint value){target[at]=(byte)(value>>24);target[at+1]=(byte)(value>>16);target[at+2]=(byte)(value>>8);target[at+3]=(byte)value;}

    /// <summary>The CRC-32 of the PNG specification (polynomial 0xEDB88320).</summary>
    public static uint Crc(byte[] data)
    {
        var crc=0xFFFFFFFFu;
        foreach(var b in data){crc^=b;for(var k=0;k<8;k++)crc=(crc&1)!=0 ? 0xEDB88320u^(crc>>1):crc>>1;}
        return crc^0xFFFFFFFFu;
    }
}
