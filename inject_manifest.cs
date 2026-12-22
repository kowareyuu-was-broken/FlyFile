// Встраивает манифест (тип 1 = CREATEPROCESS_MANIFEST_RESOURCE, id 1 = MS_MANIFEST)
// в готовый exe через UpdateResource — обходит ограничение rc.exe и csc.
using System;
using System.Runtime.InteropServices;

class InjectManifest
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr BeginUpdateResource(string pFileName, bool bDeleteExistingResources);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateResource(IntPtr hUpdate, IntPtr lpType, IntPtr lpName,
        ushort wLanguage, byte[] lpData, uint cbData);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool EndUpdateResource(IntPtr hUpdate, bool fDiscard);

    static void Main(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("usage: inject <exe> <manifest>"); return; }
        byte[] manifest = System.IO.File.ReadAllBytes(args[1]);
        IntPtr h = BeginUpdateResource(args[0], false);
        if (h == IntPtr.Zero)
        {
            Console.WriteLine("BeginUpdateResource failed: " + args[0]);
            return;
        }
        bool ok = UpdateResource(h, new IntPtr(1), new IntPtr(1), 0, manifest, (uint)manifest.Length);
        Console.WriteLine("UpdateResource(manifest): " + ok);
        bool done = EndUpdateResource(h, false);
        Console.WriteLine("EndUpdateResource: " + done);
    }
}