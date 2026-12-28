using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    // 逻辑行号和卷内查询批号互相独立。用浮点像素记录视口，避免窗口缩放时整块跳动。
    internal readonly struct RowRange
    {
        internal readonly int First, Start, End;
        internal readonly double Offset;
        internal RowRange(int count,double height,double viewport,double offset)
        {
            Offset=Math.Max(0,Math.Min(count*height-viewport,offset));
            First=Math.Max(0,Math.Min(count-1,(int)Math.Floor(Offset/height)));
            Start=Math.Max(0,First-2);
            End=(int)Math.Min(count,Math.Ceiling((Offset+viewport)/height)+2);
        }
        internal static int Target(int count, int current, int delta) =>
            (int)Math.Max(0,Math.Min(count-1,(long)current+delta));
    }

    // 每帧持有稳定的卷与对象身份。滚动位置与焦点随导航帧恢复，Page 仅用于索引分块。
    internal sealed class NavFrame
    {
        internal string Volume="", Path="", Key="", Category="", Owner="", Label="", Query="", Focus="", Mode="folder";
        internal long? Bytes;
        internal int Page, Size;
        internal double ScrollY;
        internal bool ByName;
        internal long Generation;
        internal NavFrame Copy()=>(NavFrame)MemberwiseClone();
        internal string Caption => Label!=""?Label:Path.Length<=3?Path:System.IO.Path.GetFileName(Path);
    }
    internal sealed class AnalysisRow
    {
        internal string Volume="", Name="", Path="", Key="", Category="", Owner="", Role="", Reason="", Related="", Mode="folder";
        internal long? Bytes, Logical;
        internal bool Directory, Blocked;
        internal string Token => Key+"|"+Path+"|"+Owner;
    }
    internal sealed class AnalysisPage
    {
        internal List<AnalysisRow> Items = new List<AnalysisRow>();
        internal int Total;
        internal string Note;
        internal bool CanAccelerate;
        internal int Start;
        internal string Stamp;
        internal PrivateSpace AppliedPrivacy;
        internal bool Current(Snapshot data,NavFrame read,NavFrame active,string text,PrivateSpace privacy)=>
            read.Mode=="search" && active?.Mode=="search" && read.ByName==active.ByName &&
            read.Query==active.Query && read.Query==text && ReferenceEquals(AppliedPrivacy,privacy) &&
            Stamp==ReadStamp(data,read);
        internal static string ReadStamp(Snapshot data,NavFrame frame)=>
            string.Join("|",data.Volumes.Where(v=>frame.Mode=="search" || v.Id==frame.Volume)
                .Select(v=>v.Id+":"+v.Generation+":"+v.Revision+":"+v.Online+":"+v.ConnectionPending+":"+(v.IndexError!=null)));
        internal AnalysisRow At(int index)=>index>=Start && index-Start<Items.Count ? Items[index-Start] : null;

        internal int Missing(RowRange range,int size)
        {
            if(Items.Count==Total)return -1;
            if(At(range.First)==null)return range.First/size;
            if(range.Start<Start)return (Start-1)/size;
            if((long)range.End+6>Start+Items.Count && Start+Items.Count<Total)
                return (Start+Items.Count)/size;
            return -1;
        }
        internal void Include(AnalysisPage batch,int number,int size,RowRange range)
        {
            int first=number*size;
            if(batch.Total!=Total || batch.Items.Count!=Math.Min(size,Total-first))
                throw new IOException("索引已变化，请刷新后重试。");
            if(first==Start+Items.Count)Items.AddRange(batch.Items);
            else if(first+batch.Items.Count==Start)
            {
                Items.InsertRange(0,batch.Items);
                Start=first;
            }
            else {Start=first;Items=batch.Items;}
            int lower=Math.Max(0,range.Start/size-1)*size;
            int upper=(int)Math.Min(Total,((long)range.End/size+2)*size);
            if(lower>Start)
            {
                Items.RemoveRange(0,lower-Start);
                Start=lower;
            }
            if(upper<Start+Items.Count)Items.RemoveRange(upper-Start,Items.Count-(upper-Start));
        }
    }
}
