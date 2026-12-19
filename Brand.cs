using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Collections.Generic;
namespace DiskRescue {
    internal static class Brand {
        public static readonly Color Canvas=Color.FromArgb(15,20,26), Panel=Color.FromArgb(23,31,39), Elevated=Color.FromArgb(30,39,47), Border=Color.FromArgb(47,63,73), Text=Color.FromArgb(231,242,245), Muted=Color.FromArgb(155,179,190), Teal=Color.FromArgb(81,224,201), DeepTeal=Color.FromArgb(24,112,103);
        public static Bitmap Mark(int size){
            var bmp=new Bitmap(size,size,PixelFormat.Format32bppArgb);
            using(var g=Graphics.FromImage(bmp)){
                g.SmoothingMode=SmoothingMode.AntiAlias;g.PixelOffsetMode=PixelOffsetMode.HighQuality;g.Clear(Canvas);g.ScaleTransform(size/256f,size/256f);
                using(var p=new Pen(Color.FromArgb(43,65,77),3)){g.DrawEllipse(p,25,25,206,206);g.DrawEllipse(p,76,76,104,104);}
                using(var brush=new SolidBrush(Color.FromArgb(19,35,43)))g.FillEllipse(brush,29,29,198,198);
                using(var p=new Pen(Color.FromArgb(40,66,78),3))g.DrawEllipse(p,74,74,108,108);
                using(var grad=new LinearGradientBrush(new Rectangle(45,45,166,166),Teal,Color.FromArgb(14,139,155),90))
                using(var pen=new Pen(grad,10)){g.DrawArc(pen,50,50,156,156,-66,306);}
                using(var white=new SolidBrush(Color.FromArgb(230,247,247))){
                    g.FillPolygon(white,new[]{new Point(94,49),new Point(114,49),new Point(114,178),new Point(163,178),new Point(163,198),new Point(94,198)});
                }
                using(var p=new Pen(Teal,4.8f)){p.LineJoin=LineJoin.Round;g.DrawLines(p,new[]{new Point(8,133),new Point(61,133),new Point(80,110),new Point(101,153),new Point(125,130),new Point(248,130)});}
                using(var t=new SolidBrush(Teal)){g.FillEllipse(t,112,114,30,30);g.FillRectangle(t,184,24,13,13);}
                using(var t=new SolidBrush(Color.FromArgb(46,151,145))){g.FillRectangle(t,206,8,9,9);g.FillRectangle(t,222,34,7,7);}
            }
            return bmp;
        }
        internal static void WriteIcon(string path){
            var frames=new List<byte[]>();int[] sizes={16,24,32,48,64,128,256};
            foreach(int n in sizes)using(var b=Mark(n))using(var m=new MemoryStream()){b.Save(m,ImageFormat.Png);frames.Add(m.ToArray());}
            using(var f=new FileStream(path,FileMode.Create,FileAccess.Write))using(var w=new BinaryWriter(f)){
                w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)sizes.Length);int at=6+16*sizes.Length;
                for(int i=0;i<sizes.Length;i++){w.Write((byte)(sizes[i]==256?0:sizes[i]));w.Write((byte)(sizes[i]==256?0:sizes[i]));w.Write((byte)0);w.Write((byte)0);w.Write((ushort)1);w.Write((ushort)32);w.Write(frames[i].Length);w.Write(at);at+=frames[i].Length;}
                foreach(var b in frames)w.Write(b);
            }
        }
    }
    internal static class MakeIcon {
        static int Main(string[] args){Brand.WriteIcon(args[0]);using(var b=Brand.Mark(256))b.Save(args[1],ImageFormat.Png);return 0;}
    }
}
