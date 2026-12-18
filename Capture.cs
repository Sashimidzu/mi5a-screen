using System.Reflection;
using System.Runtime.InteropServices;
#if WINDOWS
using System.Drawing.Imaging;
#endif

record Display(int Id, int Width, int Height, Func<int, byte[]> Grab);

static class Capture
{
    public static byte[] Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("mi5a." + name)
            ?? throw new FileNotFoundException(name);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static Display[] Demo() => Enumerable.Range(1, 2).Select(id =>
    {
        var frames = Enumerable.Range(0, 8).Select(n => Resource($"demo.d{id}_{n}.jpg")).ToArray();
        return new Display(id, 1280, 720, _ => frames[Environment.TickCount64 / 250 % frames.Length]);
    }).ToArray();

#if WINDOWS
    public static Display[] Monitors()
    {
        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        return Screen.AllScreens.Select((s, i) =>
        {
            var rect = s.Bounds;
            return new Display(i + 1, rect.Width, rect.Height, quality =>
            {
                using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(bitmap))
                    g.CopyFromScreen(rect.Location, Point.Empty, rect.Size, CopyPixelOperation.SourceCopy);
                using var data = new MemoryStream();
                using var options = new EncoderParameters(1);
                options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                bitmap.Save(data, codec, options);
                return data.ToArray();
            });
        }).ToArray();
    }
#else
    public static Display[] Monitors() => OperatingSystem.IsMacOS() ? Mac.Displays() : [];
#endif
}

#if !WINDOWS
static class Mac
{
    const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string IO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
    [DllImport(CG)] static extern int CGGetActiveDisplayList(uint max, uint[] ids, out uint count);
    [DllImport(CG)] static extern nint CGDisplayPixelsWide(uint id);
    [DllImport(CG)] static extern nint CGDisplayPixelsHigh(uint id);
    [DllImport(CG)] static extern nint CGDisplayCreateImage(uint id);
    [DllImport(CG)] static extern byte CGPreflightScreenCaptureAccess();
    [DllImport(CG)] static extern byte CGRequestScreenCaptureAccess();
    [DllImport(CF)] static extern nint CFDataCreateMutable(nint allocator, nint capacity);
    [DllImport(CF)] static extern nint CFDataGetLength(nint data);
    [DllImport(CF)] static extern nint CFDataGetBytePtr(nint data);
    [DllImport(CF)] static extern nint CFStringCreateWithCString(nint alloc, string str, uint enc);
    [DllImport(CF)] static extern nint CFNumberCreate(nint alloc, int type, ref double value);
    [DllImport(CF)] static extern nint CFDictionaryCreate(nint alloc, ref nint key, ref nint val, nint count, nint kc, nint vc);
    [DllImport(CF)] static extern void CFRelease(nint ptr);
    [DllImport(IO)] static extern nint CGImageDestinationCreateWithData(nint data, nint type, nint count, nint options);
    [DllImport(IO)] static extern void CGImageDestinationAddImage(nint target, nint image, nint properties);
    [DllImport(IO)] static extern byte CGImageDestinationFinalize(nint target);
    static readonly nint Jpeg = CFStringCreateWithCString(0, "public.jpeg", 0x08000100);
    static readonly nint QualityKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(IO),
        "kCGImageDestinationLossyCompressionQuality"));

    public static Display[] Displays()
    {
        uint[] ids = new uint[32];
        if (CGGetActiveDisplayList(32, ids, out var count) != 0) return [];
        return ids.Take((int)count).Select((id, i) => new Display(i + 1, (int)CGDisplayPixelsWide(id),
            (int)CGDisplayPixelsHigh(id), quality => Grab(id, quality))).ToArray();
    }

    static byte[] Grab(uint id, int quality)
    {
        if (CGPreflightScreenCaptureAccess() == 0 && CGRequestScreenCaptureAccess() == 0)
            throw new UnauthorizedAccessException();
        nint image = CGDisplayCreateImage(id);
        if (image == 0) throw new InvalidOperationException();
        nint data = 0, dest = 0, number = 0, props = 0;
        try
        {
            data = CFDataCreateMutable(0, 0);
            dest = CGImageDestinationCreateWithData(data, Jpeg, 1, 0);
            if (dest == 0) throw new InvalidOperationException();
            double q = quality / 100.0;
            var key = QualityKey;
            number = CFNumberCreate(0, 13, ref q);
            props = CFDictionaryCreate(0, ref key, ref number, 1, 0, 0);
            CGImageDestinationAddImage(dest, image, props);
            if (CGImageDestinationFinalize(dest) == 0) throw new InvalidOperationException();
            byte[] bytes = new byte[(int)CFDataGetLength(data)];
            Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            foreach (var ptr in new[] { dest, data, props, number, image })
                if (ptr != 0) CFRelease(ptr);
        }
    }
}
#endif
