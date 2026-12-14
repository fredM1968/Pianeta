using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Pianeta.Core.Poa {

    // 1.13.0 : déclarations reprises de PlayerOneCamera.h et de PlayerOneCameraDLL.cs, le wrapper C# officiel de Player One
    // (SDK caméras, API 3.x). Sous Windows, « long » vaut 32 bits : int ici. Les booléens du SDK (POABool) sont des int.

    internal enum PoaBool { False = 0, True = 1 }

    internal enum PoaBayer { RG = 0, BG = 1, GR = 2, GB = 3, Mono = -1 }

    internal enum PoaImgFormat { Raw8 = 0, Raw16 = 1, Rgb24 = 2, Mono8 = 3, End = -1 }

    internal enum PoaError {
        Ok = 0, InvalidIndex = 1, InvalidId = 2, InvalidConfig = 3, InvalidArgument = 4, NotOpened = 5, DeviceNotFound = 6,
        OutOfLimit = 7, ExposureFailed = 8, Timeout = 9, SizeLess = 10, Exposing = 11, Pointer = 12, ConfCannotWrite = 13,
        ConfCannotRead = 14, AccessDenied = 15, OperationFailed = 16, MemoryFailed = 17
    }

    internal enum PoaCameraState { Closed = 0, Opened = 1, Exposing = 2 }

    internal enum PoaValueType { Int = 0, Float = 1, Bool = 2 }

    internal enum PoaConfig {
        Exposure = 0,            // µs
        Gain = 1,
        HardwareBin = 2,         // booléen : binning fait par le capteur
        Temperature = 3,
        WbR = 4, WbG = 5, WbB = 6,
        Offset = 7,
        AutoExpoMaxGain = 8, AutoExpoMaxExposure = 9, AutoExpoBrightness = 10,
        GuideNorth = 11, GuideSouth = 12, GuideEast = 13, GuideWest = 14,
        EGain = 15,
        CoolerPower = 16, TargetTemp = 17, Cooler = 18, Heater = 19, HeaterPower = 20, FanPower = 21,
        FlipNone = 22, FlipHori = 23, FlipVert = 24, FlipBoth = 25,
        FrameLimit = 26,         // images par seconde au plus, 0 = sans limite
        Hqi = 27,                // « High Quality Image » (caméras couleur)
        UsbBandwidthLimit = 28,  // %
        PixelBinSum = 29,        // booléen : binning en somme (sinon moyenne)
        MonoBin = 30             // booléen : binning d'une caméra couleur rendu en monochrome
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PoaCameraProperties {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public byte[] CameraNameBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] CustomIdBytes;
        public int CameraID;
        public int MaxWidth;
        public int MaxHeight;
        public int BitDepth;
        public PoaBool IsColorCamera;
        public PoaBool IsHasSt4Port;
        public PoaBool IsHasCooler;
        public PoaBool IsUsb3Speed;
        public PoaBayer BayerPattern;
        public double PixelSize;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] SerialBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] SensorNameBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public byte[] LocalPathBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] Bins;         // terminé par 0
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] ImgFormats;   // PoaImgFormat, terminé par -1
        public PoaBool IsSupportHardBin;
        public int ProductId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 248)] public byte[] Reserved;

        public string Name => PoaSdk.Text(CameraNameBytes);
        public string Serial => PoaSdk.Text(SerialBytes);
        public string SensorName => PoaSdk.Text(SensorNameBytes);
    }

    /// <summary>Valeur d'un réglage (union du SDK : entier, réel ou booléen au même endroit, 8 octets).</summary>
    [StructLayout(LayoutKind.Explicit)]
    internal struct PoaConfigValue {
        [FieldOffset(0)] public int IntValue;
        [FieldOffset(0)] public double FloatValue;
        [FieldOffset(0)] public PoaBool BoolValue;

        public static PoaConfigValue OfInt(int v) => new PoaConfigValue { IntValue = v };
        public static PoaConfigValue OfBool(bool v) => new PoaConfigValue { BoolValue = v ? PoaBool.True : PoaBool.False };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PoaConfigAttributes {
        public PoaBool IsSupportAuto;
        public PoaBool IsWritable;
        public PoaBool IsReadable;
        public PoaConfig ConfigId;
        public PoaValueType ValueType;
        public PoaConfigValue MaxValue;
        public PoaConfigValue MinValue;
        public PoaConfigValue DefaultValue;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] NameBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] DescriptionBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] Reserved;

        public string Name => PoaSdk.Text(NameBytes);
    }

    /// <summary>
    /// Fonctions du SDK Player One utilisées par Pianeta. La DLL est celle que NINA a déjà chargée (pilote Player One de NINA) :
    /// selon la version du SDK, la DLL 64 bits s'appelle PlayerOneCamera.dll ou PlayerOneCamera_x64.dll ; NativeLibraries
    /// renvoie vers celle qui est chargée, pour ne jamais ouvrir une seconde copie du SDK (qui verrait la caméra fermée).
    /// </summary>
    internal static class PoaSdk {

        private const string Dll = "PlayerOneCamera";
        public const string DllFile = "PlayerOneCamera.dll";
        public const string DllFileX64 = "PlayerOneCamera_x64.dll";

        /// <summary>Nom de la DLL Player One chargée par NINA, ou null.</summary>
        public static string LoadedDll() =>
            NativeLibraries.FindLoadedModule(DllFile) != null ? DllFile :
            NativeLibraries.FindLoadedModule(DllFileX64) != null ? DllFileX64 : null;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int POAGetCameraCount();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetCameraProperties(int index, out PoaCameraProperties properties);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetCameraState(int cameraId, out PoaCameraState state);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetConfigsCount(int cameraId, out int count);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetConfigAttributes(int cameraId, int configIndex, out PoaConfigAttributes attributes);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POASetConfig(int cameraId, PoaConfig config, PoaConfigValue value, PoaBool isAuto);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetConfig(int cameraId, PoaConfig config, out PoaConfigValue value, out PoaBool isAuto);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POASetImageStartPos(int cameraId, int startX, int startY);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetImageStartPos(int cameraId, out int startX, out int startY);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POASetImageSize(int cameraId, int width, int height);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetImageSize(int cameraId, out int width, out int height);

        /// <summary>Change aussi la taille et la position de la zone (divisées par le binning) : à appeler avant elles.</summary>
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POASetImageBin(int cameraId, int bin);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetImageBin(int cameraId, out int bin);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POASetImageFormat(int cameraId, PoaImgFormat format);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetImageFormat(int cameraId, out PoaImgFormat format);

        /// <summary>singleFrame faux : vidéo continue, chaque image lue par POAGetImageData ; vrai : une seule pose.</summary>
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAStartExposure(int cameraId, PoaBool singleFrame);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAStopExposure(int cameraId);

        /// <summary>Attend l'image suivante au plus timeoutMs (-1 : sans limite). Taille : largeur × hauteur × 1 (RAW8) ou 2 (RAW16).</summary>
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetImageData(int cameraId, IntPtr buffer, int bufferSize, int timeoutMs);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern PoaError POAGetDroppedImagesCount(int cameraId, out int droppedCount);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int POAGetAPIVersion();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr POAGetSDKVersion();

        internal static string Text(byte[] bytes) {
            if (bytes == null) return "";
            int n = Array.IndexOf(bytes, (byte)0);
            return Encoding.ASCII.GetString(bytes, 0, n < 0 ? bytes.Length : n).Trim();
        }

        public static string Version() {
            try {
                var p = POAGetSDKVersion();
                string v = p == IntPtr.Zero ? "" : (Marshal.PtrToStringAnsi(p) ?? "").Trim();
                int api = 0;
                try { api = POAGetAPIVersion(); } catch (Exception) { }
                return api > 0 ? $"{v} (API {api})".Trim() : v;
            } catch (Exception) { return ""; }
        }

        /// <summary>Message lisible pour un code d'erreur du SDK.</summary>
        public static string Describe(PoaError e) {
            switch (e) {
                case PoaError.NotOpened: return "caméra non ouverte";
                case PoaError.DeviceNotFound: return "caméra débranchée";
                case PoaError.Timeout: return "délai dépassé";
                case PoaError.Exposing: return "pose ou vidéo en cours";
                case PoaError.OutOfLimit: return "valeur hors limites";
                case PoaError.SizeLess: return "tampon trop petit";
                case PoaError.InvalidArgument: return "valeur refusée";
                case PoaError.ExposureFailed: return "pose échouée";
                case PoaError.ConfCannotWrite: return "réglage en lecture seule";
                case PoaError.AccessDenied: return "accès refusé";
                case PoaError.OperationFailed: return "opération échouée";
                default: return e.ToString();
            }
        }
    }
}
