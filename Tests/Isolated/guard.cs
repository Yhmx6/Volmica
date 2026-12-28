using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
internal static class Guard
{
    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint value);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool GetUserObjectInformationW(IntPtr handle, int type, byte[] buffer,int len,out int written);
    static byte[] Read(IntPtr h,int type)
    {
        var bytes=new byte[640];
        if(h==IntPtr.Zero || !GetUserObjectInformationW(h,type,bytes,bytes.Length,out int size) || size<2 || size>bytes.Length)
            throw new Exception("No desktop metadata");
        return bytes;
    }
    static string Name(IntPtr h)=>Encoding.Unicode.GetString(Read(h,2)).TrimEnd('\0');
    static string expectedStation,expectedDesktop;
    internal static void Verify()
    {
        IntPtr station=GetProcessWindowStation(), desktop=GetThreadDesktop(GetCurrentThreadId());
        var name=Name(station);
        if(string.IsNullOrWhiteSpace(name) || name.Equals("WinSta0",StringComparison.OrdinalIgnoreCase) ||
            (BitConverter.ToUInt32(Read(station,1),8)&1)!=0 ||
            name!=expectedStation || Name(desktop)!=expectedDesktop ||
            !System.Text.RegularExpressions.Regex.IsMatch(expectedDesktop,@"^WSM_Visual_[a-f0-9]{32}$"))
            throw new Exception("Required private noninteractive station not present");
    }
    [STAThread] public static int Main(string[] args)
    {
        SetErrorMode(0x8003);
        if(args.Length!=3)return 77;
        expectedStation=args[1];expectedDesktop=args[2];
        try{Verify();}catch{return 78;}
        using var output=new StreamWriter(new FileStream("isolated.log",FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(false)){AutoFlush=true};
        Console.SetOut(output);Console.SetError(output);
        Console.WriteLine($"isolation=verified station={expectedStation} desktop={expectedDesktop} WSF_VISIBLE=0");
        try{Screens.Run(args[0]);Verify();Console.WriteLine("PASS isolated fixture");return 0;}
        catch(Exception ex){Console.WriteLine(ex.ToString());return 1;}
    }
}
