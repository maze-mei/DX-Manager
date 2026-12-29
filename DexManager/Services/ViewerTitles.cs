using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
namespace DexManager.Services
{
    internal sealed class ViewerTitles
    {
        private readonly Dictionary<IntPtr,Tuple<int,string,string>> written = new Dictionary<IntPtr,Tuple<int,string,string>>();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder b,int max);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr w,string text,uint flags,uint timeout,out IntPtr result);
        internal void Update(Dictionary<IntPtr,Tuple<int,string>> windows)
        {
            int pid;
            foreach(var h in new List<IntPtr>(written.Keys))
                if(GetWindowThreadProcessId(h,out pid)==0 || pid!=written[h].Item1) written.Remove(h);
            foreach(var item in windows) {
                var h=item.Key;
                if(h==IntPtr.Zero || GetWindowThreadProcessId(h,out pid)==0 || pid!=item.Value.Item1) continue;
                var b=new StringBuilder(2048);
                if(GetWindowText(h,b,b.Capacity)<=0 || b.Length>=2047) continue;
                Tuple<int,string,string> previous;
                var original=written.TryGetValue(h,out previous) && previous.Item3==b.ToString()?previous.Item2:b.ToString();
                var text=original+item.Value.Item2;
                if(text==b.ToString() || GetWindowThreadProcessId(h,out pid)==0 || pid!=item.Value.Item1) continue;
                IntPtr result;
                if(SendMessageTimeout(h,12,IntPtr.Zero,text,34,150,out result)!=IntPtr.Zero)
                    written[h]=Tuple.Create(pid,original,text);
            }
        }
    }
}
