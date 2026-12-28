using System.Runtime.InteropServices;

namespace MusicBox.App;

internal enum PixelKind { Light = 10, Depth = 40, Slope = 34, Glow = 26, Screen = 87 }
internal enum Mix { Replace, Add, Over }

/// <summary>A texture on the graphics card. It can be drawn into, read by a shader, or both.</summary>
internal sealed unsafe class GpuImage(int width, int height) : IDisposable
{
    public int Width => width;
    public int Height => height;
    internal void* Texture, Target, View, Depth;

    public void Dispose()
    {
        Gpu.Release(ref Target);
        Gpu.Release(ref View);
        Gpu.Release(ref Depth);
        Gpu.Release(ref Texture);
    }
}

/// <summary>Rows of data the processor writes and a shader reads.</summary>
internal sealed unsafe class GpuBuffer : IDisposable
{
    internal void* Data, View;
    internal int Bytes;

    public void Dispose()
    {
        Gpu.Release(ref View);
        Gpu.Release(ref Data);
    }
}

/// <summary>The picture that WPF shows. WPF only takes Direct3D 9 surfaces, so both versions share its memory.</summary>
internal sealed unsafe class GpuScreen : IDisposable
{
    public required GpuImage Image { get; init; }
    public nint Surface => (nint)surface;
    internal void* surface, texture;

    public void Dispose()
    {
        Image.Dispose();
        Gpu.Release(ref surface);
        Gpu.Release(ref texture);
    }
}

/// <summary>A mark in the work of the card. It tells when everything before it is done.</summary>
internal sealed unsafe class GpuFence : IDisposable
{
    internal void* Query;
    public void Dispose() => Gpu.Release(ref Query);
}

/// <summary>
/// The part of Direct3D 11 that the stage needs, called straight through its COM tables, so the program
/// takes no package for it. The device lives on the graphics card that shows the window.
/// </summary>
internal sealed unsafe class Gpu : IDisposable
{
    [DllImport("d3d9.dll")] static extern int Direct3DCreate9Ex(uint version, void** direct3D);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(Guid* id, void** factory);
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(void* adapter, int driver, nint software, uint flags, int* levels, uint count, uint version,
        void** device, int* level, void** context);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint fallback);
    [DllImport("user32.dll")] static extern nint GetDesktopWindow();

    static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid SharedResource = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");

    void* device, context, direct9, device9;
    long card;
    public string Name { get; private set; } = "";
    readonly void*[] mixes = new void*[3], depths = new void*[3], samplers = new void*[3];
    void* raster;

    static void** Table(void* com) => *(void***)com;

    internal static void Release(ref void* com)
    {
        if (com == null) return;
        ((delegate* unmanaged<void*, uint>)Table(com)[2])(com);
        com = null;
    }

    static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    Gpu() { }

    /// <summary>Null when this computer has no suitable graphics card or its driver refuses.</summary>
    /// <param name="window">Decides the card: a shared picture must stay on the one that shows it.</param>
    public static Gpu? Open(nint window)
    {
        var gpu = new Gpu();
        try
        {
            gpu.Connect(window);
            return gpu;
        }
        catch (Exception e) when (e is COMException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException
            or ArgumentException or OutOfMemoryException or InvalidOperationException or UnauthorizedAccessException or NotImplementedException)
        {
            gpu.Dispose();
            return null;
        }
    }

    void Connect(nint window)
    {
        void* created;
        Check(Direct3DCreate9Ex(32, &created));
        direct9 = created;
        card = CardOf(window, out uint index);

        var present = new PresentParameters { Width = 1, Height = 1, SwapEffect = 1, Window = GetDesktopWindow(), Windowed = 1 };
        // Hardware vertices, calls from more than one thread, and leave the precision of the processor alone.
        Check(((delegate* unmanaged<void*, uint, int, nint, uint, PresentParameters*, void*, void**, int>)Table(direct9)[20])
            (direct9, index, 1, GetDesktopWindow(), 0x40 | 0x4 | 0x2, &present, null, &created));
        device9 = created;

        void* factory = null, adapter = null;
        try
        {
            fixed (Guid* id = &Factory1) Check(CreateDXGIFactory1(id, &factory));
            var description = stackalloc byte[312];
            for (uint i = 0; ; i++)
            {
                void* candidate;
                if (((delegate* unmanaged<void*, uint, void**, int>)Table(factory)[12])(factory, i, &candidate) < 0)
                    throw new NotSupportedException();
                Check(((delegate* unmanaged<void*, byte*, int>)Table(candidate)[10])(candidate, description));
                if (*(long*)(description + 296) == card)
                {
                    adapter = candidate;
                    Name = new string((char*)description);
                    break;
                }
                Release(ref candidate);
            }
            int wanted = 0xB000, level;
            void* made, commands;
            Check(D3D11CreateDevice(adapter, 0, 0, 0x20, &wanted, 1, 7, &made, &level, &commands));
            device = made;
            context = commands;
        }
        finally
        {
            Release(ref adapter);
            Release(ref factory);
        }
        CreateStates();
    }

    long CardOf(nint window, out uint index)
    {
        index = 0;
        nint monitor = MonitorFromWindow(window, 1);
        uint count = ((delegate* unmanaged<void*, uint>)Table(direct9)[4])(direct9);
        for (uint i = 0; i < count; i++)
            if (((delegate* unmanaged<void*, uint, nint>)Table(direct9)[15])(direct9, i) == monitor) index = i;
        long found;
        Check(((delegate* unmanaged<void*, uint, long*, int>)Table(direct9)[21])(direct9, index, &found));
        return found;
    }

    /// <summary>False once the window has moved to a screen that another card drives.</summary>
    public bool Serves(nint window)
    {
        nint now = MonitorFromWindow(window, 1);
        if (now == screen) return true;
        screen = now;
        return CardOf(window, out _) == card;
    }

    nint screen;

    void CreateStates()
    {
        void* made;
        for (int i = 0; i < 3; i++)
        {
            // All colours are premultiplied. Light is added, and a body covers what lies behind it.
            var blend = new BlendDescription { Enabled = i == 0 ? 0 : 1, Source = 2, Target = i == 1 ? 2 : 6, Operation = 1,
                SourceAlpha = 2, TargetAlpha = i == 1 ? 2 : 6, OperationAlpha = 1, Channels = 15 };
            Check(((delegate* unmanaged<void*, BlendDescription*, void**, int>)Table(device)[20])(device, &blend, &made));
            mixes[i] = made;
            // 0 ignores depth, 1 only tests it, 2 tests and writes it.
            var depth = new DepthDescription { Enabled = i == 0 ? 0 : 1, Write = i == 2 ? 1 : 0, Compare = 4 };
            Check(((delegate* unmanaged<void*, DepthDescription*, void**, int>)Table(device)[21])(device, &depth, &made));
            depths[i] = made;
            var sampler = new SamplerDescription { Filter = i == 2 ? 0x55 : 0x15, U = i == 1 ? 1 : 3, V = i == 1 ? 1 : 3, W = 3,
                Anisotropy = i == 2 ? 8u : 1, Compare = 8, Finest = 0, Coarsest = float.MaxValue };
            Check(((delegate* unmanaged<void*, SamplerDescription*, void**, int>)Table(device)[23])(device, &sampler, &made));
            samplers[i] = made;
        }
        var shape = new RasterDescription { Fill = 3, Cull = 1, ClipDepth = 1, Multisample = 1 };
        Check(((delegate* unmanaged<void*, RasterDescription*, void**, int>)Table(device)[22])(device, &shape, &made));
        raster = made;
    }

    public GpuImage Image(int width, int height, PixelKind kind, int samples = 1) => Image(width, height, kind, samples, false);

    GpuImage Image(int width, int height, PixelKind kind, int samples, bool shared)
    {
        var image = new GpuImage(width, height);
        try
        {
            bool depth = kind == PixelKind.Depth;
            var layout = new TextureDescription { Width = (uint)width, Height = (uint)height, Levels = 1, Layers = 1, Format = (int)kind,
                Samples = (uint)samples, Bind = depth ? 0x40u : 0x28, Misc = shared ? 2u : 0 };
            void* made;
            Check(((delegate* unmanaged<void*, TextureDescription*, void*, void**, int>)Table(device)[5])(device, &layout, null, &made));
            image.Texture = made;
            if (depth)
            {
                Check(((delegate* unmanaged<void*, void*, void*, void**, int>)Table(device)[10])(device, image.Texture, null, &made));
                image.Depth = made;
                return image;
            }
            Check(((delegate* unmanaged<void*, void*, void*, void**, int>)Table(device)[9])(device, image.Texture, null, &made));
            image.Target = made;
            Check(((delegate* unmanaged<void*, void*, void*, void**, int>)Table(device)[7])(device, image.Texture, null, &made));
            image.View = made;
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>Pictures of one size as the layers of one texture, with smaller copies when asked for.</summary>
    /// <param name="layers">Premultiplied BGRA.</param>
    public GpuImage Pictures(int width, int height, IReadOnlyList<uint[]> layers, bool smaller)
    {
        int levels = 1;
        if (smaller) for (int side = Math.Max(width, height); side > 1; side /= 2) levels++;
        var image = new GpuImage(width, height);
        try
        {
            var layout = new TextureDescription { Width = (uint)width, Height = (uint)height, Levels = (uint)levels, Layers = (uint)layers.Count,
                Format = (int)PixelKind.Screen, Samples = 1, Bind = smaller ? 0x28u : 8, Misc = smaller ? 1u : 0 };
            void* made;
            Check(((delegate* unmanaged<void*, TextureDescription*, void*, void**, int>)Table(device)[5])(device, &layout, null, &made));
            image.Texture = made;
            var view = new ViewDescription { Format = (int)PixelKind.Screen, Dimension = 5, Levels = (uint)levels, Layers = (uint)layers.Count };
            Check(((delegate* unmanaged<void*, void*, ViewDescription*, void**, int>)Table(device)[7])(device, image.Texture, &view, &made));
            image.View = made;
            for (int i = 0; i < layers.Count; i++)
                fixed (uint* pixels = layers[i])
                    ((delegate* unmanaged<void*, void*, uint, void*, void*, uint, uint, void>)Table(context)[48])
                        (context, image.Texture, (uint)(i * levels), null, pixels, (uint)width * 4, 0);
            if (smaller) ((delegate* unmanaged<void*, void*, void>)Table(context)[54])(context, image.View);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public GpuScreen Screen(int width, int height)
    {
        var screen = new GpuScreen { Image = Image(width, height, PixelKind.Screen, 1, true) };
        try
        {
            void* resource, texture, surface;
            fixed (Guid* id = &SharedResource)
                Check(((delegate* unmanaged<void*, Guid*, void**, int>)Table(screen.Image.Texture)[0])(screen.Image.Texture, id, &resource));
            nint handle;
            int shared = ((delegate* unmanaged<void*, nint*, int>)Table(resource)[8])(resource, &handle);
            Release(ref resource);
            Check(shared);
            Check(((delegate* unmanaged<void*, uint, uint, uint, uint, int, int, void**, nint*, int>)Table(device9)[23])
                (device9, (uint)width, (uint)height, 1, 1, 21, 0, &texture, &handle));
            screen.texture = texture;
            Check(((delegate* unmanaged<void*, uint, void**, int>)Table(texture)[18])(texture, 0, &surface));
            screen.surface = surface;
            return screen;
        }
        catch
        {
            screen.Dispose();
            throw;
        }
    }

    public GpuFence Fence()
    {
        long kind = 0;
        void* made;
        Check(((delegate* unmanaged<void*, long*, void**, int>)Table(device)[24])(device, &kind, &made));
        return new GpuFence { Query = made };
    }

    public GpuBuffer Rows<T>(int count) where T : unmanaged
    {
        var buffer = new GpuBuffer { Bytes = count * sizeof(T) };
        void* made;
        var layout = new BufferDescription { Bytes = (uint)buffer.Bytes, Usage = 2, Bind = 8, Access = 0x10000, Misc = 0x40, Stride = (uint)sizeof(T) };
        Check(((delegate* unmanaged<void*, BufferDescription*, void*, void**, int>)Table(device)[3])(device, &layout, null, &made));
        buffer.Data = made;
        Check(((delegate* unmanaged<void*, void*, void*, void**, int>)Table(device)[7])(device, buffer.Data, null, &made));
        buffer.View = made;
        return buffer;
    }

    public GpuBuffer Constants<T>() where T : unmanaged
    {
        var buffer = new GpuBuffer { Bytes = (sizeof(T) + 15) & ~15 };
        void* made;
        var layout = new BufferDescription { Bytes = (uint)buffer.Bytes, Usage = 2, Bind = 4, Access = 0x10000 };
        Check(((delegate* unmanaged<void*, BufferDescription*, void*, void**, int>)Table(device)[3])(device, &layout, null, &made));
        buffer.Data = made;
        return buffer;
    }

    public void Write<T>(GpuBuffer buffer, ReadOnlySpan<T> rows) where T : unmanaged
    {
        if (rows.IsEmpty) return;
        Mapped memory;
        Check(((delegate* unmanaged<void*, void*, uint, int, uint, Mapped*, int>)Table(context)[14])(context, buffer.Data, 0, 4, 0, &memory));
        MemoryMarshal.AsBytes(rows).CopyTo(new Span<byte>(memory.Data, buffer.Bytes));
        ((delegate* unmanaged<void*, void*, uint, void>)Table(context)[15])(context, buffer.Data, 0);
    }

    public nint VertexShader(ReadOnlySpan<byte> code) => Shader(code, 12);
    public nint PixelShader(ReadOnlySpan<byte> code) => Shader(code, 15);

    nint Shader(ReadOnlySpan<byte> code, int slot)
    {
        void* made;
        fixed (byte* start = code)
            Check(((delegate* unmanaged<void*, void*, nuint, void*, void**, int>)Table(device)[slot])(device, start, (nuint)code.Length, null, &made));
        return (nint)made;
    }

    public static void Free(nint shader)
    {
        void* com = (void*)shader;
        Release(ref com);
    }

    /// <summary>Sets what stays the same through a whole frame.</summary>
    public void Begin(GpuBuffer scene, GpuBuffer step, params ReadOnlySpan<GpuBuffer> rows)
    {
        var data = stackalloc void*[2] { scene.Data, step.Data };
        ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[7])(context, 0, 2, data);
        ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[16])(context, 0, 2, data);
        ((delegate* unmanaged<void*, int, void>)Table(context)[24])(context, 4);
        ((delegate* unmanaged<void*, void*, void>)Table(context)[43])(context, raster);
        fixed (void** all = samplers)
        {
            ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[10])(context, 0, 3, all);
            ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[26])(context, 0, 3, all);
        }
        for (int i = 0; i < rows.Length; i++)
        {
            void* view = rows[i].View;
            ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[25])(context, (uint)i, 1, &view);
            ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[8])(context, (uint)i, 1, &view);
        }
    }

    public void Into(GpuImage target, GpuImage? depth = null, bool clear = false)
    {
        void* view = target.Target;
        ((delegate* unmanaged<void*, uint, void**, void*, void>)Table(context)[33])(context, 1, &view, depth == null ? null : depth.Depth);
        var area = new Viewport { Width = target.Width, Height = target.Height, Far = 1 };
        ((delegate* unmanaged<void*, uint, Viewport*, void>)Table(context)[44])(context, 1, &area);
        if (depth != null) ((delegate* unmanaged<void*, void*, uint, float, byte, void>)Table(context)[53])(context, depth.Depth, 1, 1, 0);
        if (!clear) return;
        var nothing = stackalloc float[4];
        ((delegate* unmanaged<void*, void*, float*, void>)Table(context)[50])(context, target.Target, nothing);
    }

    public void Read(int slot, GpuImage? image)
    {
        void* view = image == null ? null : image.View;
        ((delegate* unmanaged<void*, uint, uint, void**, void>)Table(context)[8])(context, (uint)slot, 1, &view);
    }

    /// <param name="depth">0 ignores depth, 1 only tests it, 2 tests and writes it.</param>
    public void Draw(nint vertex, nint pixel, Mix mix, int depth, int vertices, int instances = 1)
    {
        if (instances <= 0) return;
        ((delegate* unmanaged<void*, void*, void**, uint, void>)Table(context)[11])(context, (void*)vertex, null, 0);
        ((delegate* unmanaged<void*, void*, void**, uint, void>)Table(context)[9])(context, (void*)pixel, null, 0);
        ((delegate* unmanaged<void*, void*, float*, uint, void>)Table(context)[35])(context, mixes[(int)mix], null, uint.MaxValue);
        ((delegate* unmanaged<void*, void*, uint, void>)Table(context)[36])(context, depths[depth], 0);
        ((delegate* unmanaged<void*, uint, uint, uint, uint, void>)Table(context)[21])(context, (uint)vertices, (uint)instances, 0, 0);
    }

    /// <summary>Averages the samples of each pixel.</summary>
    public void Resolve(GpuImage from, GpuImage to, PixelKind kind) =>
        ((delegate* unmanaged<void*, void*, uint, void*, uint, int, void>)Table(context)[57])(context, to.Texture, 0, from.Texture, 0, (int)kind);

    /// <summary>Hands everything so far to the card. <see cref="Ready"/> tells when it is done.</summary>
    public void Finish(GpuFence fence)
    {
        ((delegate* unmanaged<void*, void*, void>)Table(context)[28])(context, fence.Query);
        ((delegate* unmanaged<void*, void>)Table(context)[111])(context);
        // A lost device shows up here, and only here.
        Check(((delegate* unmanaged<void*, int>)Table(device)[39])(device));
    }

    public bool Ready(GpuFence fence)
    {
        int done;
        int result = ((delegate* unmanaged<void*, void*, void*, uint, uint, int>)Table(context)[29])(context, fence.Query, &done, 4, 1);
        Check(result);
        return result == 0;
    }

    /// <summary>Copies one picture onto another of the same size and kind.</summary>
    public void Copy(GpuImage from, GpuImage to) =>
        ((delegate* unmanaged<void*, void*, void*, void>)Table(context)[47])(context, to.Texture, from.Texture);

    /// <summary>Copies a picture back to the processor. Waits for the card, so it is for stills only.</summary>
    public byte[] Pixels(GpuImage image, PixelKind kind, int bytes = 4)
    {
        void* copy;
        var layout = new TextureDescription { Width = (uint)image.Width, Height = (uint)image.Height, Levels = 1, Layers = 1,
            Format = (int)kind, Samples = 1, Usage = 3, Access = 0x20000 };
        Check(((delegate* unmanaged<void*, TextureDescription*, void*, void**, int>)Table(device)[5])(device, &layout, null, &copy));
        try
        {
            ((delegate* unmanaged<void*, void*, void*, void>)Table(context)[47])(context, copy, image.Texture);
            Mapped memory;
            Check(((delegate* unmanaged<void*, void*, uint, int, uint, Mapped*, int>)Table(context)[14])(context, copy, 0, 1, 0, &memory));
            var pixels = new byte[image.Width * image.Height * bytes];
            for (int y = 0; y < image.Height; y++)
                new ReadOnlySpan<byte>((byte*)memory.Data + y * memory.RowPitch, image.Width * bytes).CopyTo(pixels.AsSpan(y * image.Width * bytes));
            ((delegate* unmanaged<void*, void*, uint, void>)Table(context)[15])(context, copy, 0);
            return pixels;
        }
        finally { Release(ref copy); }
    }

    public void Dispose()
    {
        if (context != null) ((delegate* unmanaged<void*, void>)Table(context)[110])(context);
        for (int i = 0; i < 3; i++)
        {
            Release(ref mixes[i]);
            Release(ref depths[i]);
            Release(ref samplers[i]);
        }
        Release(ref raster);
        Release(ref context);
        Release(ref device);
        Release(ref device9);
        Release(ref direct9);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PresentParameters
    {
        public uint Width, Height;
        public int Format;
        public uint Count;
        public int Samples;
        public uint Quality;
        public int SwapEffect;
        public nint Window;
        public int Windowed, AutoDepth, DepthFormat;
        public uint Flags, RefreshRate, Interval;
    }

    struct TextureDescription { public uint Width, Height, Levels, Layers; public int Format; public uint Samples, Quality; public int Usage; public uint Bind, Access, Misc; }
    struct BufferDescription { public uint Bytes; public int Usage; public uint Bind, Access, Misc, Stride; }
    struct ViewDescription { public int Format, Dimension; public uint FirstLevel, Levels, FirstLayer, Layers; }
    struct Mapped { public void* Data; public int RowPitch, DepthPitch; }
    struct Viewport { public float X, Y, Width, Height, Near, Far; }
    struct RasterDescription { public int Fill, Cull, CounterClockwise, Bias; public float BiasClamp, SlopeBias; public int ClipDepth, Scissor, Multisample, SmoothLines; }
    struct SamplerDescription { public int Filter, U, V, W; public float Bias; public uint Anisotropy; public int Compare; public float B0, B1, B2, B3, Finest, Coarsest; }

    [StructLayout(LayoutKind.Sequential, Size = 264)]
    struct BlendDescription { public int Coverage, Independent, Enabled, Source, Target, Operation, SourceAlpha, TargetAlpha, OperationAlpha; public byte Channels; }

    [StructLayout(LayoutKind.Sequential, Size = 52)]
    struct DepthDescription { public int Enabled, Write, Compare; }
}
