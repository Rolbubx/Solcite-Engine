using System.Runtime.InteropServices;

namespace SolciteEngine.Core;

/// <summary>
/// The few functions of OpenAL Soft the engine uses, loaded from the library shipped beside the game (never the system's
/// OpenAL32.dll, which lacks the effects and the loopback device). See THIRD-PARTY-NOTICES.txt: it is LGPL.
/// </summary>
internal static unsafe class OpenAl
{
    // ---- ALC -------------------------------------------------------------------------------------

    public const int Frequency = 0x1007, MonoSources = 0x1010, StereoSources = 0x1011, MaxAuxiliarySends = 0x20003;
    public const int FormatChannels = 0x1990, FormatType = 0x1991, Hrtf = 0x1992, OutputLimiter = 0x199A;
    public const int StereoSoft = 0x1501, FloatSoft = 0x1406;

    public static delegate* unmanaged[Cdecl]<byte*, IntPtr> LoopbackOpenDevice;
    public static delegate* unmanaged[Cdecl]<IntPtr, void*, int, void> RenderSamples;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr> CreateContext;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte> MakeContextCurrent;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> DestroyContext;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte> CloseDevice;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, byte> ResetDevice;

    // ---- AL --------------------------------------------------------------------------------------

    public const int SourceRelative = 0x202, Pitch = 0x1003, Position = 0x1004, Buffer = 0x1009, Gain = 0x100A, MaxGain = 0x100E;
    public const int SourceState = 0x1010, Playing = 0x1012, BuffersQueued = 0x1015, BuffersProcessed = 0x1016;
    public const int RolloffFactor = 0x1021, SampleOffset = 0x1025, Looping = 0x1007, DirectChannels = 0x1033;
    public const int FormatMonoFloat = 0x10010, FormatStereoFloat = 0x10011;

    public static delegate* unmanaged[Cdecl]<int, uint*, void> GenSources;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> DeleteSources;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> GenBuffers;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> DeleteBuffers;
    public static delegate* unmanaged[Cdecl]<uint, int, void*, int, int, void> BufferData;
    public static delegate* unmanaged[Cdecl]<uint, int, int, void> Sourcei;
    public static delegate* unmanaged[Cdecl]<uint, int, float, void> Sourcef;
    public static delegate* unmanaged[Cdecl]<uint, int, float, float, float, void> Source3f;
    public static delegate* unmanaged[Cdecl]<uint, int, int, int, int, void> Source3i;
    public static delegate* unmanaged[Cdecl]<uint, int, int*, void> GetSourcei;
    public static delegate* unmanaged[Cdecl]<uint, void> SourcePlay;
    public static delegate* unmanaged[Cdecl]<uint, void> SourceStop;
    public static delegate* unmanaged[Cdecl]<uint, int, uint*, void> SourceQueueBuffers;
    public static delegate* unmanaged[Cdecl]<uint, int, uint*, void> SourceUnqueueBuffers;
    public static delegate* unmanaged[Cdecl]<int> GetError;

    // ---- EFX (filters and reverb) ----------------------------------------------------------------

    public const int DirectFilter = 0x20005, AuxiliarySendFilter = 0x20006;
    public const int EffectType = 0x8001, EffectReverb = 0x0001, FilterType = 0x8001, FilterLowPass = 0x0001;
    public const int LowPassGain = 0x0001, LowPassGainHf = 0x0002, EffectSlotEffect = 0x0001, EffectSlotGain = 0x0002;
    public const int ReverbDensity = 0x0001, ReverbDiffusion = 0x0002, ReverbGain = 0x0003, ReverbGainHf = 0x0004,
        ReverbDecayTime = 0x0005, ReverbDecayHfRatio = 0x0006, ReverbReflectionsGain = 0x0007, ReverbReflectionsDelay = 0x0008,
        ReverbLateGain = 0x0009, ReverbLateDelay = 0x000A;

    public static delegate* unmanaged[Cdecl]<int, uint*, void> GenEffects;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> DeleteEffects;
    public static delegate* unmanaged[Cdecl]<uint, int, int, void> Effecti;
    public static delegate* unmanaged[Cdecl]<uint, int, float, void> Effectf;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> GenFilters;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> DeleteFilters;
    public static delegate* unmanaged[Cdecl]<uint, int, int, void> Filteri;
    public static delegate* unmanaged[Cdecl]<uint, int, float, void> Filterf;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> GenEffectSlots;
    public static delegate* unmanaged[Cdecl]<int, uint*, void> DeleteEffectSlots;
    public static delegate* unmanaged[Cdecl]<uint, int, int, void> EffectSloti;
    public static delegate* unmanaged[Cdecl]<uint, int, float, void> EffectSlotf;

    private static readonly object Gate = new();
    private static bool _loaded;

    /// <summary>Loads the library once. Throws a <see cref="DllNotFoundException"/> or <see cref="EntryPointNotFoundException"/>.</summary>
    public static void Load()
    {
        lock (Gate)
        {
            if (_loaded) return;
            var lib = Open();

            IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
            LoopbackOpenDevice = (delegate* unmanaged[Cdecl]<byte*, IntPtr>)F("alcLoopbackOpenDeviceSOFT");
            RenderSamples = (delegate* unmanaged[Cdecl]<IntPtr, void*, int, void>)F("alcRenderSamplesSOFT");
            CreateContext = (delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr>)F("alcCreateContext");
            MakeContextCurrent = (delegate* unmanaged[Cdecl]<IntPtr, byte>)F("alcMakeContextCurrent");
            DestroyContext = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("alcDestroyContext");
            CloseDevice = (delegate* unmanaged[Cdecl]<IntPtr, byte>)F("alcCloseDevice");
            ResetDevice = (delegate* unmanaged[Cdecl]<IntPtr, int*, byte>)F("alcResetDeviceSOFT");

            GenSources = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alGenSources");
            DeleteSources = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alDeleteSources");
            GenBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alGenBuffers");
            DeleteBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alDeleteBuffers");
            BufferData = (delegate* unmanaged[Cdecl]<uint, int, void*, int, int, void>)F("alBufferData");
            Sourcei = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F("alSourcei");
            Sourcef = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F("alSourcef");
            Source3f = (delegate* unmanaged[Cdecl]<uint, int, float, float, float, void>)F("alSource3f");
            Source3i = (delegate* unmanaged[Cdecl]<uint, int, int, int, int, void>)F("alSource3i");
            GetSourcei = (delegate* unmanaged[Cdecl]<uint, int, int*, void>)F("alGetSourcei");
            SourcePlay = (delegate* unmanaged[Cdecl]<uint, void>)F("alSourcePlay");
            SourceStop = (delegate* unmanaged[Cdecl]<uint, void>)F("alSourceStop");
            SourceQueueBuffers = (delegate* unmanaged[Cdecl]<uint, int, uint*, void>)F("alSourceQueueBuffers");
            SourceUnqueueBuffers = (delegate* unmanaged[Cdecl]<uint, int, uint*, void>)F("alSourceUnqueueBuffers");
            GetError = (delegate* unmanaged[Cdecl]<int>)F("alGetError");

            GenEffects = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alGenEffects");
            DeleteEffects = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alDeleteEffects");
            Effecti = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F("alEffecti");
            Effectf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F("alEffectf");
            GenFilters = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alGenFilters");
            DeleteFilters = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alDeleteFilters");
            Filteri = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F("alFilteri");
            Filterf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F("alFilterf");
            GenEffectSlots = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alGenAuxiliaryEffectSlots");
            DeleteEffectSlots = (delegate* unmanaged[Cdecl]<int, uint*, void>)F("alDeleteAuxiliaryEffectSlots");
            EffectSloti = (delegate* unmanaged[Cdecl]<uint, int, int, void>)F("alAuxiliaryEffectSloti");
            EffectSlotf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)F("alAuxiliaryEffectSlotf");
            _loaded = true;
        }
    }

    private static IntPtr Open()
    {
        string name = OperatingSystem.IsWindows() ? "soft_oal.dll" : OperatingSystem.IsMacOS() ? "libopenal.dylib" : "libopenal.so";
        // beside the game (a published one), else where the NuGet package puts it (dotnet run, tests)
        if (NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name), out var lib)) return lib;
        if (NativeLibrary.TryLoad(name, typeof(OpenAl).Assembly, null, out lib)) return lib;
        throw new DllNotFoundException($"{name} (OpenAL Soft) was not found beside the game.");
    }
}
