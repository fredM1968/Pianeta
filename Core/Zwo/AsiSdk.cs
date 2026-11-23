using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Pianeta.Core.Zwo {

    // Déclarations reprises de ASICamera2.h (SDK ZWO). Sous Windows, « long » vaut 32 bits : int ici.

    internal enum AsiError {
        Success = 0, InvalidIndex, InvalidId, InvalidControlType, CameraClosed, CameraRemoved, InvalidPath, InvalidFileFormat,
        InvalidSize, InvalidImgType, OutOfBoundary, Timeout, InvalidSequence, BufferTooSmall, VideoModeActive, ExposureInProgress,
        GeneralError, InvalidMode
    }

    internal enum AsiControl {
        Gain = 0, Exposure = 1, Gamma = 2, WbR = 3, WbB = 4, Offset = 5, BandwidthOverload = 6, Overclock = 7, Temperature = 8,
        Flip = 9, AutoMaxGain = 10, AutoMaxExp = 11, AutoTargetBrightness = 12, HardwareBin = 13, HighSpeedMode = 14
    }

    internal enum AsiImgType { Raw8 = 0, Rgb24 = 1, Raw16 = 2, Y8 = 3, End = -1 }

    internal enum AsiBayer { RG = 0, BG = 1, GR = 2, GB = 3 }

    internal enum AsiExposureStatus { Idle = 0, Working = 1, Success = 2, Failed = 3 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AsiCameraInfo {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] NameBytes;
        public int CameraID;
        public int MaxHeight;
        public int MaxWidth;
        public int IsColorCam;
        public int BayerPattern;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public int[] SupportedBins;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] SupportedVideoFormat;
        public double PixelSize;
        public int MechanicalShutter;
        public int ST4Port;
        public int IsCoolerCam;
        public int IsUSB3Host;
        public int IsUSB3Camera;
        public float ElecPerADU;
        public int BitDepth;
        public int IsTriggerCam;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] Unused;

        public string Name => AsiSdk.Text(NameBytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AsiControlCaps {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] NameBytes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] DescriptionBytes;
        public int MaxValue;
        public int MinValue;
        public int DefaultValue;
        public int IsAutoSupported;
        public int IsWritable;
        public int ControlType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Unused;

        public string Name => AsiSdk.Text(NameBytes);
    }

    /// <summary>Fonctions du SDK ZWO utilisées par Pianeta (la DLL est celle que NINA a déjà chargée).</summary>
    internal static class AsiSdk {

        private const string Dll = "ASICamera2";
        public const string DllFile = "ASICamera2.dll";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int ASIGetNumOfConnectedCameras();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetCameraProperty(out AsiCameraInfo info, int cameraIndex);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetNumOfControls(int cameraId, out int numberOfControls);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetControlCaps(int cameraId, int controlIndex, out AsiControlCaps caps);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetControlValue(int cameraId, AsiControl control, out int value, out int isAuto);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASISetControlValue(int cameraId, AsiControl control, int value, int isAuto);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASISetROIFormat(int cameraId, int width, int height, int bin, AsiImgType imageType);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetROIFormat(int cameraId, out int width, out int height, out int bin, out AsiImgType imageType);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASISetStartPos(int cameraId, int startX, int startY);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetStartPos(int cameraId, out int startX, out int startY);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetDroppedFrames(int cameraId, out int droppedFrames);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIStartVideoCapture(int cameraId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIStopVideoCapture(int cameraId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetVideoData(int cameraId, IntPtr buffer, int bufferSize, int waitMs);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern AsiError ASIGetExpStatus(int cameraId, out AsiExposureStatus status);

        internal static string Text(byte[] bytes) {
            if (bytes == null) return "";
            int n = Array.IndexOf(bytes, (byte)0);
            return Encoding.ASCII.GetString(bytes, 0, n < 0 ? bytes.Length : n).Trim();
        }

        /// <summary>Message lisible pour un code d'erreur du SDK.</summary>
        public static string Describe(AsiError e) {
            switch (e) {
                case AsiError.CameraClosed: return "caméra fermée";
                case AsiError.CameraRemoved: return "caméra débranchée";
                case AsiError.Timeout: return "délai dépassé";
                case AsiError.VideoModeActive: return "mode vidéo déjà actif";
                case AsiError.ExposureInProgress: return "pose en cours";
                case AsiError.InvalidSize: return "taille de zone refusée";
                case AsiError.OutOfBoundary: return "zone hors du capteur";
                case AsiError.BufferTooSmall: return "tampon trop petit";
                default: return e.ToString();
            }
        }
    }
}
