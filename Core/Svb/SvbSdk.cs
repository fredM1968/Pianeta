using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Pianeta.Core.Svb {

    // Déclarations reprises de SVBCameraSDK.h (SDK SVBony, version 1.13). Sous Windows, « long » vaut 32 bits : int ici.

    internal enum SvbError {
        Success = 0, InvalidIndex, InvalidId, InvalidControlType, CameraClosed, CameraRemoved, InvalidPath, InvalidFileFormat,
        InvalidSize, InvalidImgType, OutOfBoundary, Timeout, InvalidSequence, BufferTooSmall, VideoModeActive, ExposureInProgress,
        GeneralError, InvalidMode, InvalidDirection, UnknownSensorType
    }

    internal enum SvbControl {
        Gain = 0, Exposure = 1, Gamma = 2, GammaContrast = 3, WbR = 4, WbG = 5, WbB = 6, Flip = 7, FrameSpeedMode = 8,
        Contrast = 9, Sharpness = 10, Saturation = 11, AutoTargetBrightness = 12, BlackLevel = 13, CoolerEnable = 14,
        TargetTemperature = 15, CurrentTemperature = 16, CoolerPower = 17, BadPixelCorrection = 18, BadPixelThreshold = 19
    }

    internal enum SvbImgType { Raw8 = 0, Raw10 = 1, Raw12 = 2, Raw14 = 3, Raw16 = 4, Y8 = 5, Y10 = 6, Y12 = 7, Y14 = 8, Y16 = 9, Rgb24 = 10, Rgb32 = 11, End = -1 }

    internal enum SvbBayer { RG = 0, BG = 1, GR = 2, GB = 3 }

    internal enum SvbCameraMode { Normal = 0, TrigSoft = 1, TrigRiseEdge = 2, TrigFallEdge = 3, TrigDoubleEdge = 4, TrigHighLevel = 5, TrigLowLevel = 6, End = -1 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SvbCameraInfo {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] FriendlyNameBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] SerialBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PortTypeBytes;
        public uint DeviceID;
        public int CameraID;

        public string Name => SvbSdk.Text(FriendlyNameBytes);
        public string Serial => SvbSdk.Text(SerialBytes);
        public string PortType => SvbSdk.Text(PortTypeBytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SvbCameraProperty {
        public int MaxHeight;
        public int MaxWidth;
        public int IsColorCam;
        public int BayerPattern;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public int[] SupportedBins;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] SupportedVideoFormat;
        public int MaxBitDepth;
        public int IsTriggerCam;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SvbControlCaps {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] NameBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] DescriptionBytes;
        public int MaxValue;
        public int MinValue;
        public int DefaultValue;
        public int IsAutoSupported;
        public int IsWritable;
        public int ControlType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Unused;

        public string Name => SvbSdk.Text(NameBytes);
    }

    /// <summary>Fonctions du SDK SVBony utilisées par Pianeta (la DLL est celle que NINA a déjà chargée).</summary>
    internal static class SvbSdk {

        private const string Dll = "SVBCameraSDK";
        public const string DllFile = "SVBCameraSDK.dll";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int SVBGetNumOfConnectedCameras();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetCameraInfo(out SvbCameraInfo info, int cameraIndex);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetCameraProperty(int cameraId, out SvbCameraProperty property);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetNumOfControls(int cameraId, out int numberOfControls);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetControlCaps(int cameraId, int controlIndex, out SvbControlCaps caps);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetControlValue(int cameraId, SvbControl control, out int value, out int isAuto);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBSetControlValue(int cameraId, SvbControl control, int value, int isAuto);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetOutputImageType(int cameraId, out SvbImgType imageType);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBSetOutputImageType(int cameraId, SvbImgType imageType);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBSetROIFormat(int cameraId, int startX, int startY, int width, int height, int bin);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetROIFormat(int cameraId, out int startX, out int startY, out int width, out int height, out int bin);

        /// <summary>mode : 0 = moyenne des pixels regroupés, 1 = somme (SVBSetROIFormat fait la somme).</summary>
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBSetROIFormatEx(int cameraId, int startX, int startY, int width, int height, int bin, int mode);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetROIFormatEx(int cameraId, out int startX, out int startY, out int width, out int height, out int bin, out int mode);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetDroppedFrames(int cameraId, out int droppedFrames);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBStartVideoCapture(int cameraId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBStopVideoCapture(int cameraId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetVideoData(int cameraId, IntPtr buffer, int bufferSize, int waitMs);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBGetCameraMode(int cameraId, out SvbCameraMode mode);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern SvbError SVBSetCameraMode(int cameraId, SvbCameraMode mode);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr SVBGetSDKVersion();

        internal static string Text(byte[] bytes) {
            if (bytes == null) return "";
            int n = Array.IndexOf(bytes, (byte)0);
            return Encoding.ASCII.GetString(bytes, 0, n < 0 ? bytes.Length : n).Trim();
        }

        public static string Version() {
            try {
                var p = SVBGetSDKVersion();
                return p == IntPtr.Zero ? "" : (Marshal.PtrToStringAnsi(p) ?? "").Trim();
            } catch (Exception) { return ""; }
        }

        /// <summary>Message lisible pour un code d'erreur du SDK.</summary>
        public static string Describe(SvbError e) {
            switch (e) {
                case SvbError.CameraClosed: return "caméra fermée";
                case SvbError.CameraRemoved: return "caméra débranchée";
                case SvbError.Timeout: return "délai dépassé";
                case SvbError.VideoModeActive: return "mode vidéo déjà actif";
                case SvbError.ExposureInProgress: return "pose en cours";
                case SvbError.InvalidSize: return "taille de zone refusée";
                case SvbError.OutOfBoundary: return "zone hors du capteur";
                case SvbError.BufferTooSmall: return "tampon trop petit";
                case SvbError.InvalidSequence: return "ordre des appels refusé (vidéo arrêtée ?)";
                case SvbError.InvalidMode: return "mode refusé";
                default: return e.ToString();
            }
        }
    }
}
