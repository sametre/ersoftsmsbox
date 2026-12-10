using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace ERSoftSMSBox;

internal static class AppBrand
{
    private static readonly Lazy<byte[]> CachedIcon=new(BuildIconBytes);
    internal static void Draw(Graphics graphics, RectangleF bounds)
    {
        GraphicsState state=graphics.Save();
        graphics.TranslateTransform(bounds.X,bounds.Y);
        graphics.ScaleTransform(bounds.Width/128f,bounds.Height/128f);
        graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using GraphicsPath shape=new();
        shape.AddArc(2,2,36,36,180,90);shape.AddArc(90,2,36,36,270,90);
        shape.AddArc(90,90,36,36,0,90);shape.AddArc(2,90,36,36,90,90);shape.CloseFigure();
        using LinearGradientBrush background=new(new Rectangle(0,0,128,128),Color.FromArgb(15,30,57),Color.FromArgb(26,71,115),45);
        graphics.FillPath(background,shape);
        using Pen envelope=new(Color.White,6){LineJoin=LineJoin.Round};
        graphics.DrawRectangle(envelope,27,40,74,49);
        graphics.DrawLines(envelope,new[]{new Point(28,41),new Point(64,67),new Point(100,41)});
        using SolidBrush badge=new(Color.FromArgb(38,211,183));
        graphics.FillEllipse(badge,88,23,23,23);
        using Pen check=new(Color.FromArgb(15,30,57),3){StartCap=LineCap.Round,EndCap=LineCap.Round};
        graphics.DrawLines(check,new[]{new Point(94,34),new Point(98,38),new Point(105,30)});
        graphics.Restore(state);
    }

    internal static byte[] IconBytes()=>CachedIcon.Value;
    private static byte[] BuildIconBytes()
    {
        int[] sizes={16,32,48,64,128,256};
        byte[][] images=new byte[sizes.Length][];
        for(int i=0;i<sizes.Length;i++)
        {
            using Bitmap bitmap=new(sizes[i],sizes[i],PixelFormat.Format32bppArgb);
            using(Graphics graphics=Graphics.FromImage(bitmap))Draw(graphics,new RectangleF(0,0,sizes[i],sizes[i]));
            using MemoryStream image=new();bitmap.Save(image,ImageFormat.Png);images[i]=image.ToArray();
        }
        using MemoryStream output=new();using BinaryWriter writer=new(output);
        writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)sizes.Length);
        int offset=6+16*sizes.Length;
        for(int i=0;i<sizes.Length;i++)
        {
            writer.Write((byte)(sizes[i]==256?0:sizes[i]));writer.Write((byte)(sizes[i]==256?0:sizes[i]));
            writer.Write((byte)0);writer.Write((byte)0);writer.Write((ushort)1);writer.Write((ushort)32);
            writer.Write(images[i].Length);writer.Write(offset);offset+=images[i].Length;
        }
        foreach(byte[] image in images)writer.Write(image);
        return output.ToArray();
    }

    internal static Icon CreateIcon()
    {
        using MemoryStream stream=new(IconBytes());using Icon icon=new(stream);
        return (Icon)icon.Clone();
    }
}
