using System;
using System.Collections.Generic;
using System.Windows;

namespace SpaceManager
{
    // 根层最多八类，比较面板最多三十项。保留阅读顺序，在有限的切法中兼顾块形与小字的可读性。
    internal sealed class OverviewLayout
    {
        private sealed class Division
        {
            internal int At;
            internal bool Across;
            internal Division First,Last;
        }

        private Division root;
        private double[] saved;
        private double ratio;
        internal const int Limit=30;
        private readonly double[] prefix=new double[Limit+1];

        private static double[] Areas(IList<SpaceNode> items,double w,double h)
        {
            int n=items.Count;
            var value=new double[n];
            double sum=0,peak=0;
            for(int i=0;i<n;i++)
            {
                value[i]=Math.Pow(Math.Max(0,items[i].Bytes??0),.91);
                peak=Math.Max(peak,value[i]);sum+=value[i];
            }
            if(sum<=0){for(int i=0;i<n;i++)value[i]=1d/n;return value;}
            // 给每项留出同样的阅读底限，其余面积才按占用分配，避免把低于阈值的几类全部抹平。
            double minimum=Math.Min(.50/n,Math.Max(.010,6400/(w*h)));
            double limit=n==2?.79:n<=4?.63:.50;
            double largest=peak/sum;
            if(largest>limit)minimum=Math.Max(minimum,(largest-limit)/(n*largest-1));
            for(int i=0;i<n;i++)value[i]=minimum+(1-n*minimum)*value[i]/sum;
            return value;
        }

        private bool Keep(double[] shares,double aspect)
        {
            if(root==null || saved.Length!=shares.Length || aspect>ratio*1.25 || aspect<ratio*.80)return false;
            for(int i=0;i<shares.Length;i++)
                if(Math.Abs(shares[i]-saved[i])>.10*saved[i])return false;
            return true;
        }

        // 只用稳定的长宽比区间选拓扑。连续缩放时边界可以移动，不用每一像素都重新选邻居。
        private void Choose(double[] shares,double aspect)
        {
            if(Keep(shares,aspect))return;
            ratio=Math.Pow(1.38,Math.Round(Math.Log(aspect)/Math.Log(1.38)));
            saved=shares;
            for(int i=0;i<shares.Length;i++)prefix[i+1]=prefix[i]+shares[i];
            Solve(0,shares.Length,ratio,double.PositiveInfinity,out root);
        }
        private static double Shape(double aspect)
        {
            double ratio=aspect/1.10;
            double cost=Math.Max(ratio,1/ratio)-1;
            return cost*(cost+.25);
        }
        private double Solve(int first,int end,double aspect,double budget,out Division choice)
        {
            choice=null;
            if(end-first==1)return Shape(aspect);
            double total=prefix[end]-prefix[first],best=budget;
            if(end-first>8)
            {
                // 长序列先按累计占用分成两组，只在小组内搜索切法，限制每次调整尺寸的工作量。
                int mid=first+1;
                double half=prefix[first]+total*.5;
                while(mid+1<end && Math.Abs(prefix[mid+1]-half)<Math.Abs(prefix[mid]-half))mid++;
                double fraction=(prefix[mid]-prefix[first])/total;
                var branch=choice=new Division{At=mid,Across=aspect>=1};
                double Part(double share)=>branch.Across ? aspect*share : aspect/share;
                double score=Solve(first,mid,Part(fraction),double.PositiveInfinity,out branch.First);
                return score+Solve(mid,end,Part(1-fraction),double.PositiveInfinity,out branch.Last);
            }
            int cut=0;
            bool across=false;
            Division left=null,right=null;
            for(int i=first+1;i<end;i++)
            {
                double f=(prefix[i]-prefix[first])/total;
                for(int axis=0;axis<2;axis++)
                {
                    bool horizontal=axis==0 ? aspect>=1 : aspect<1;
                    double p=horizontal?aspect*f:aspect/f;
                    double q=horizontal?aspect*(1-f):aspect/(1-f);
                    double penalty=.035*Math.Abs(f-.5)+(axis==0?0:.015);
                    if(i+1==end && Shape(q)+penalty>=best)continue;
                    double cost=penalty+Solve(first,i,p,best-penalty,out var a);
                    if(cost>=best)continue;
                    cost+=Solve(i,end,q,best-cost,out var b);
                    if(cost>=best)continue;
                    best=cost;cut=i;across=horizontal;left=a;right=b;
                }
            }
            if(cut==0)return double.PositiveInfinity;
            choice=new Division{At=cut,Across=across,First=left,Last=right};
            return best;
        }
        private void Cut(Division split,int start,int end,Rect box,Rect[] rects)
        {
            if(end-start==1){rects[start]=box;return;}
            var i=split.At;
            double f=(prefix[i]-prefix[start])/(prefix[end]-prefix[start]);
            var a=box;var b=box;
            if(split.Across){a.Width=box.Width*f;b.X=a.Right;b.Width=box.Width-a.Width;}
            else{a.Height=box.Height*f;b.Y=a.Bottom;b.Height=box.Height-a.Height;}
            Cut(split.First,start,i,a,rects);
            Cut(split.Last,i,end,b,rects);
        }

        internal TileSpot[] Arrange(IList<SpaceNode> items,double width,double height,double gap)
        {
            int n=items.Count;
            if(n==0 || width<1 || height<1)return Array.Empty<TileSpot>();
            if(n>Limit)throw new ArgumentOutOfRangeException(nameof(items));
            if(n==1)return new[]{TileSpot.Panel(new Rect(0,0,width,height),Math.Min(gap,Math.Min(width,height)*.15))};
            var shares=Areas(items,width,height);
            Choose(shares,width/height);
            var rects=new Rect[n];var spots=new TileSpot[n];
            double area=width*height;
            double visible=area;
            var full=new Rect(0,0,width,height);
            for(int i=0;i<n;i++)prefix[i+1]=prefix[i]+area*shares[i];
            Cut(root,0,n,full,rects);
            // 从真实缝隙面积反求每块外框所需面积；只移动切线，不改变选定的邻接关系。
            for(int i=0;i<n;i++)gap=Math.Min(gap,.19*Math.Min(rects[i].Width,rects[i].Height));
            for(int pass=0;pass<12;pass++)
            {
                visible=area;
                for(int i=0;i<n;i++)visible-=gap*(rects[i].Width+rects[i].Height-gap);
                double maxError=0;
                for(int i=0;i<n;i++)
                {
                    var box=rects[i];
                    double required=visible*shares[i]+gap*(box.Width+box.Height-gap);
                    maxError=Math.Max(maxError,Math.Abs(required-box.Width*box.Height));
                    prefix[i+1]=prefix[i]+required;
                }
                if(maxError<.000001)break;
                Cut(root,0,n,full,rects);
            }
            for(int i=0;i<n;i++)spots[i]=TileSpot.Panel(rects[i],gap);
            return spots;
        }
    }
}
