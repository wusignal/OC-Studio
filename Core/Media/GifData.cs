using System.Buffers.Binary;

namespace OCStudio.Core;

// Scan the container without inflating frames or discarding timing, disposal,
// loop counts or palettes. The native image decoder reads the original bytes.
internal static class GifData
{
    public static bool Check(Stream input,string extension)
    {
        Span<byte> header=stackalloc byte[13];
        input.Position=0;
        bool signature=input.Length>=13;
        if(signature)
        {
            input.ReadExactly(header);
            signature=header[..6].SequenceEqual("GIF89a"u8)||header[..6].SequenceEqual("GIF87a"u8);
        }
        input.Position=0;
        if(!signature&&extension!=".gif")return false;
        static void Require(bool ok)
        {
            if(!ok)throw new InvalidDataException("GIF 格式无效或数据不完整。");
        }
        Require(signature);
        if(input.Length>512L*1024*1024)throw new InvalidDataException("GIF 超过 512 MiB。");
        int width=BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        int height=BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        Require(width>0&&height>0&&(long)width*height<=32_000_000);
        void Skip(int n)
        {
            Require(input.Length-input.Position>=n);
            input.Position+=n;
        }
        void Palette(byte flags)
        {
            if((flags&128)!=0)Skip(6<<(flags&7));
        }
        int Byte(){int b=input.ReadByte();Require(b>=0);return b;}
        int frames=0;
        input.Position=13;
        Palette(header[10]);
        while(true)
        {
            int kind=Byte();
            if(kind==0x3B)break;
            if(kind==0x21)Byte();
            else
            {
                Require(kind==0x2C&&++frames<=65535);
                input.ReadExactly(header[..9]);
                int w=BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
                int h=BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
                Require(w>0&&h>0&&w<=width&&h<=height);
                Palette(header[8]);
                Require(Byte() is >=1 and <=8);
            }
            int size=Byte();
            if(kind==0x2C)Require(size>0);
            while(size!=0){Skip(size);size=Byte();}
        }
        Require(frames>0);
        input.Position=0;
        return true;
    }
}
