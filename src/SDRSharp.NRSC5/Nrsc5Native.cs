using System.Runtime.InteropServices;

namespace SDRSharp.NRSC5;

internal static class Nrsc5Native
{
    internal const double NativeFmSampleRate = 744187.5;
    internal const double AudioSampleRate = 44100.0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void EventCallback(IntPtr evt, IntPtr opaque);

    static Nrsc5Native()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Keep native DLLs outside Plugins: SDR# recursively inspects that tree
        // and would try to load native dependencies as managed plugins.
        if (Directory.Exists(RuntimeDirectory)) AddDllDirectory(RuntimeDirectory);

        NativeLibrary.SetDllImportResolver(typeof(Nrsc5Native).Assembly, (name, assembly, path) =>
            name.Equals("libnrsc5", StringComparison.OrdinalIgnoreCase) ? LoadRuntimeLibnrsc5() : IntPtr.Zero);
    }

    private static string RuntimeDirectory => Path.Combine(AppContext.BaseDirectory, "NRSC5Runtime");

    /// <summary>The libnrsc5.dll in NRSC5Runtime, or zero to let the default search find one.</summary>
    private static IntPtr LoadRuntimeLibnrsc5()
    {
        var fullPath = Path.Combine(RuntimeDirectory, "libnrsc5.dll");
        return File.Exists(fullPath) ? NativeLibrary.Load(fullPath) : IntPtr.Zero;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AddDllDirectory(string newDirectory);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nrsc5_open_pipe(out IntPtr state);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void nrsc5_close(IntPtr state);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void nrsc5_start(IntPtr state);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void nrsc5_stop(IntPtr state);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nrsc5_set_mode(IntPtr state, int mode);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void nrsc5_set_callback(IntPtr state, EventCallback callback, IntPtr opaque);

    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe int nrsc5_pipe_samples_cf32(IntPtr state, float* samples, uint length);

    // Only in the libnrsc5.dll shipped with this plugin (native\patches\nrsc5-sidebands.patch).
    // Arguments are in NRSC-5 terms; translate with SidebandSelection.ToNative.
    [DllImport("libnrsc5", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nrsc5_set_sidebands(IntPtr state, int lower, int upper);

    // Must look where the DllImports look. NativeLibrary.TryLoad(name, assembly, …) skips the
    // resolver above, so in SDR# it never found the DLL in NRSC5Runtime and the boxes stayed
    // disabled; the default search is only the fallback, as it is for the DllImports.
    private static readonly Lazy<bool> SidebandExport = new(() => HasSidebandExport(LoadRuntimeLibnrsc5));

    // The panel asks while it is being built. A libnrsc5 that does not load (SDR# x86, a missing
    // libfftw3f) answers "no" here, so the panel still opens and Start() reports the load error as
    // it always has; a Lazy would otherwise cache the exception and rethrow it on every question.
    internal static bool HasSidebandExport(Func<IntPtr> loadRuntime)
    {
        try
        {
            var module = loadRuntime();
            if (module == IntPtr.Zero && !NativeLibrary.TryLoad("libnrsc5", typeof(Nrsc5Native).Assembly, null, out module))
                return false;
            return NativeLibrary.TryGetExport(module, "nrsc5_set_sidebands", out _);
        }
        catch (Exception ex) when (ex is BadImageFormatException or DllNotFoundException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the loaded libnrsc5.dll can switch a sideband off. A stock or older DLL cannot,
    /// and calling the function there would throw EntryPointNotFoundException.
    /// </summary>
    internal static bool SupportsSidebandSelection => SidebandExport.Value;
}

internal enum Nrsc5Event
{
    LostDevice = 0,
    Iq = 1,
    Sync = 2,
    LostSync = 3,
    Mer = 4,
    Ber = 5,
    Hdc = 6,
    Audio = 7,
    Id3 = 8,
    Sig = 9,
    Lot = 10,
    Sis = 11,
    Stream = 12,
    Packet = 13,
    AudioService = 14,
    StationId = 15,
    StationName = 16,
    StationSlogan = 17,
    StationMessage = 18,
    StationLocation = 19,
    AudioServiceDescriptor = 20,
    DataServiceDescriptor = 21,
    EmergencyAlert = 22,
    HereImage = 23,
    LotHeader = 24,
    LotFragment = 25,
    Agc = 26,
    ExciterInfo = 27,
    ImporterInfo = 28,
    LeapSecondOffset = 29,
    LocalTime = 30
}

internal static class Nrsc5Mime
{
    internal const uint PrimaryImage = 0xBE4B7536;
    internal const uint StationLogo = 0xD9C72536;
    internal const uint Jpeg = 0x1E653E9C;
    internal const uint Png = 0x4F328CA0;

    internal static bool IsImage(uint mime) =>
        mime is PrimaryImage or StationLogo or Jpeg or Png;
}

internal static class Nrsc5SigServiceType
{
    internal const int Audio = 0;
    internal const int Data = 1;
}

/// <summary>A component within a SIG service: its audio stream, or a data port such as its images.</summary>
internal static class Nrsc5SigComponentType
{
    internal const int Audio = 0;
    internal const int Data = 1;
}

/// <summary>Which HERE map a <c>here_image</c> event carries.</summary>
internal static class Nrsc5HereImage
{
    internal const int Traffic = 8;
    internal const int Weather = 13;

    /// <summary>A traffic map always arrives as nine tiles; weather comes whole.</summary>
    internal const int TrafficTiles = 9;
}

/// <summary>
/// Emergency alert categories from NRSC-4. An Amber alert arrives as Safety or Rescue,
/// a hurricane or a storm as Weather, an earthquake as Geophysical.
/// </summary>
internal static class Nrsc5AlertCategory
{
    internal static string Describe(int category) => category switch
    {
        1 => "Non-specific",
        2 => "Geophysical",
        3 => "Weather",
        4 => "Safety",
        5 => "Security",
        6 => "Rescue",
        7 => "Fire",
        8 => "Health",
        9 => "Environmental",
        10 => "Transportation",
        11 => "Utilities",
        12 => "Hazmat",
        30 => "Test",
        _ => ""
    };
}

/// <summary>How the location codes in an emergency alert should be read.</summary>
internal static class Nrsc5LocationFormat
{
    internal static string Describe(int format) => format switch
    {
        0 => "SAME",
        1 => "FIPS",
        2 => "ZIP",
        _ => ""
    };
}

/// <summary>
/// Byte offsets of every <c>nrsc5_event_t</c> union member this plugin reads,
/// derived from the C layout rules instead of being written out by hand.
/// Verified against upstream <c>include/nrsc5.h</c>.
///
/// The union is preceded by <c>unsigned int event</c> and then padded up to the
/// alignment of its widest member, which is a pointer on both targets.
/// </summary>
internal static class Nrsc5Layout
{
    private static readonly int Ptr = IntPtr.Size;

    /// <summary>Offset of the union relative to the start of the event struct.</summary>
    internal static readonly int Union = Align(sizeof(uint), IntPtr.Size);

    // struct { float lower; float upper; } mer;
    internal const int MerLower = 0;
    internal const int MerUpper = 4;

    // struct { float cber; } ber;
    internal const int BerCber = 0;

    // struct { unsigned int program; const uint8_t *data; size_t count; unsigned int flags; } hdc;
    internal const int HdcProgram = 0;
    internal static readonly int HdcData = Align(4, Ptr);
    internal static readonly int HdcCount = HdcData + Ptr;
    internal static readonly int HdcFlags = HdcCount + Ptr;

    // struct { unsigned int program; const int16_t *data; size_t count; } audio;
    internal const int AudioProgram = 0;
    internal static readonly int AudioData = Align(4, Ptr);
    internal static readonly int AudioCount = AudioData + Ptr;

    // struct { unsigned int program; const char *title, *artist, *album, *genre;
    //          struct { const char *owner, *id; } ufid;
    //          struct { uint32_t mime; int param; int lot; } xhdr; ... } id3;
    internal const int Id3Program = 0;
    internal static readonly int Id3Title = Align(4, Ptr);
    internal static readonly int Id3Artist = Id3Title + Ptr;
    internal static readonly int Id3Album = Id3Artist + Ptr;
    internal static readonly int Id3Genre = Id3Album + Ptr;
    internal static readonly int Id3UfidOwner = Id3Genre + Ptr;
    internal static readonly int Id3UfidId = Id3UfidOwner + Ptr;
    internal static readonly int Id3XhdrMime = Id3UfidId + Ptr;
    internal static readonly int Id3XhdrParam = Id3XhdrMime + 4;
    internal static readonly int Id3XhdrLot = Id3XhdrParam + 4;

    // struct { uint16_t port; unsigned int lot, size; uint32_t mime; const char *name;
    //          const uint8_t *data; struct tm *expiry_utc;
    //          nrsc5_sig_service_t *service; nrsc5_sig_component_t *component; } lot;
    internal const int LotPort = 0;
    internal const int LotId = 4;
    internal const int LotSize = 8;
    internal const int LotMime = 12;
    internal static readonly int LotName = Align(16, Ptr);
    internal static readonly int LotData = LotName + Ptr;
    internal static readonly int LotExpiry = LotData + Ptr;
    internal static readonly int LotService = LotExpiry + Ptr;
    internal static readonly int LotComponent = LotService + Ptr;

    // struct { unsigned int program, access, type, codec_mode, blend_control;
    //          int digital_audio_gain; unsigned int common_delay, latency; } audio_service;
    internal const int AudioServiceProgram = 0;

    // struct { nrsc5_sig_service_t *services; } sig;
    internal const int SigServices = 0;

    // struct { const char *name; } station_name;
    internal const int StationNameName = 0;

    // struct { const char *country_code; int fcc_facility_id; } station_id;
    internal const int StationIdCountryCode = 0;
    internal static readonly int StationIdFacilityId = Ptr;

    // struct { const char *slogan; } station_slogan;
    internal const int StationSloganSlogan = 0;

    // struct { const char *message; } station_message;
    internal const int StationMessageMessage = 0;

    // struct { float latitude; float longitude; int altitude; } station_location;
    internal const int StationLocationLatitude = 0;
    internal const int StationLocationLongitude = 4;
    internal const int StationLocationAltitude = 8;

    // struct { int image_type, seq, n1, n2; struct tm *time_utc;
    //          float latitude1, longitude1, latitude2, longitude2;
    //          const char *name; unsigned int size; const uint8_t *data; } here_image;
    internal const int HereImageType = 0;
    internal const int HereImageSeq = 4;
    internal const int HereImageN1 = 8;
    internal const int HereImageN2 = 12;
    internal static readonly int HereImageTime = Align(16, Ptr);
    internal static readonly int HereImageLatitude1 = HereImageTime + Ptr;
    internal static readonly int HereImageLongitude1 = HereImageLatitude1 + 4;
    internal static readonly int HereImageLatitude2 = HereImageLatitude1 + 8;
    internal static readonly int HereImageLongitude2 = HereImageLatitude1 + 12;
    internal static readonly int HereImageName = Align(HereImageLatitude1 + 16, Ptr);
    internal static readonly int HereImageSize = HereImageName + Ptr;
    internal static readonly int HereImageData = Align(HereImageSize + 4, Ptr);

    // struct { const char *message; const uint8_t *control_data; int control_data_length;
    //          int category1, category2, location_format, num_locations;
    //          const int *locations; } emergency_alert;
    internal const int AlertMessage = 0;
    internal static readonly int AlertControlData = Ptr;
    internal static readonly int AlertControlDataLength = Ptr * 2;
    internal static readonly int AlertCategory1 = AlertControlDataLength + 4;
    internal static readonly int AlertCategory2 = AlertControlDataLength + 8;
    internal static readonly int AlertLocationFormat = AlertControlDataLength + 12;
    internal static readonly int AlertNumLocations = AlertControlDataLength + 16;
    internal static readonly int AlertLocations = Align(AlertControlDataLength + 20, Ptr);

    // struct tm, as both MSVC and MinGW lay it out: nine ints, seconds first.
    internal const int TmSec = 0;
    internal const int TmMin = 4;
    internal const int TmHour = 8;
    internal const int TmMday = 12;
    internal const int TmMon = 16;
    internal const int TmYear = 20;

    // struct nrsc5_sig_service_t { next; uint8_t type; uint16_t number;
    //                              const char *name; components; audio_component; }
    internal const int SigServiceNext = 0;
    internal static readonly int SigServiceType = Ptr;
    internal static readonly int SigServiceNumber = Align(Ptr + 1, 2);
    internal static readonly int SigServiceName = Align(SigServiceNumber + 2, Ptr);
    internal static readonly int SigServiceComponents = SigServiceName + Ptr;
    internal static readonly int SigServiceAudioComponent = SigServiceComponents + Ptr;

    // struct nrsc5_sig_component_t { next; uint8_t type; uint8_t id;
    //   union { struct { uint16_t port, service_data_type; uint8_t type; uint32_t mime; } data;
    //           struct { uint8_t port, type; uint32_t mime; } audio; }; }
    // The widest union member is uint32_t, so the union starts on a 4-byte boundary.
    internal const int SigComponentNext = 0;
    internal static readonly int SigComponentType = Ptr;
    internal static readonly int SigComponentId = Ptr + 1;
    private static readonly int SigComponentUnion = Align(Ptr + 2, 4);
    internal static readonly int SigComponentDataPort = SigComponentUnion;
    internal static readonly int SigComponentDataMime = Align(SigComponentUnion + 5, 4);
    internal static readonly int SigComponentAudioPort = SigComponentUnion;
    internal static readonly int SigComponentAudioMime = Align(SigComponentUnion + 2, 4);

    private static int Align(int offset, int alignment) =>
        (offset + alignment - 1) / alignment * alignment;
}
