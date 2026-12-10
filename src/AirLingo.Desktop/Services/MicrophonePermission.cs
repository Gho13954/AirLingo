using System.Runtime.InteropServices;

namespace AirLingo.Desktop.Services
{
    public static class MicrophonePermission
    {
        private static TaskCompletionSource<bool>? _pending;
        private static readonly Lazy<IntPtr> AVFoundation = new(() => NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation"));
        private static readonly Lazy<IntPtr> BlockClass = new(() => NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteStackBlock"));
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Completion(IntPtr block, byte granted);
        private static readonly Completion Complete = (_, granted) => _pending?.TrySetResult(granted != 0);
        private static readonly Lazy<IntPtr> Descriptor = new(() =>
        {
            IntPtr descriptor = Marshal.AllocHGlobal(16);
            Marshal.WriteInt64(descriptor, 0, 0); Marshal.WriteInt64(descriptor, 8, 32);
            return descriptor;
        });

        public static async Task<bool> EnsureAsync()
        {
            if (!OperatingSystem.IsMacOS()) return true;
            _ = AVFoundation.Value;
            IntPtr device = GetClass("AVCaptureDevice");
            IntPtr media = SendString(GetClass("NSString"), Selector("stringWithUTF8String:"), "soun");
            long state = SendStatus(device, Selector("authorizationStatusForMediaType:"), media);
            if (state == 3) return true;
            if (state != 0) return false;
            if (_pending != null) return await _pending.Task;
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = pending;
            IntPtr block = Marshal.AllocHGlobal(32);
            try
            {
                Marshal.WriteIntPtr(block, 0, BlockClass.Value);
                Marshal.WriteInt32(block, 8, 0); Marshal.WriteInt32(block, 12, 0);
                Marshal.WriteIntPtr(block, 16, Marshal.GetFunctionPointerForDelegate(Complete));
                Marshal.WriteIntPtr(block, 24, Descriptor.Value);
                Request(device, Selector("requestAccessForMediaType:completionHandler:"), media, block);
                return await pending.Task;
            }
            finally { Marshal.FreeHGlobal(block); _pending = null; }
        }
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr GetClass(string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Selector(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendString(IntPtr target, IntPtr selector, string value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern long SendStatus(IntPtr target, IntPtr selector, IntPtr media);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Request(IntPtr target, IntPtr selector, IntPtr media, IntPtr callback);
    }
}
