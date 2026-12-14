using System.Reflection;
using System.Runtime.InteropServices;

namespace LuminaUI.Video.Linux;

internal static unsafe class MpvNative
{
    private const string LibMpvName = "libmpv";
    private const string LibCName = "libc.so.6";
    private static readonly string[] CandidateLibraryNames = ["libmpv.so.2", "libmpv.so.1", "libmpv.so"];

    private static readonly Lock LoadLock = new();
    private static bool resolverRegistered;
    private static IntPtr loadedHandle;
    private static bool localeConfigured;

    public const int LC_NUMERIC = 1;

    // mpv_format
    public const int MPV_FORMAT_NONE = 0;
    public const int MPV_FORMAT_STRING = 1;
    public const int MPV_FORMAT_FLAG = 3;
    public const int MPV_FORMAT_INT64 = 4;
    public const int MPV_FORMAT_DOUBLE = 5;

    // mpv_error
    public const int MPV_ERROR_LOADING_FAILED = -13;
    public const int MPV_ERROR_AO_INIT_FAILED = -14;
    public const int MPV_ERROR_VO_INIT_FAILED = -15;
    public const int MPV_ERROR_NOTHING_TO_PLAY = -16;
    public const int MPV_ERROR_UNKNOWN_FORMAT = -17;
    public const int MPV_ERROR_UNSUPPORTED = -18;

    // mpv_event_id
    public const int MPV_EVENT_NONE = 0;
    public const int MPV_EVENT_SHUTDOWN = 1;
    public const int MPV_EVENT_LOG_MESSAGE = 2;
    public const int MPV_EVENT_START_FILE = 6;
    public const int MPV_EVENT_END_FILE = 7;
    public const int MPV_EVENT_FILE_LOADED = 8;
    public const int MPV_EVENT_VIDEO_RECONFIG = 17;
    public const int MPV_EVENT_SEEK = 20;
    public const int MPV_EVENT_PLAYBACK_RESTART = 21;
    public const int MPV_EVENT_PROPERTY_CHANGE = 22;

    // mpv_end_file_reason
    public const int MPV_END_FILE_REASON_EOF = 0;
    public const int MPV_END_FILE_REASON_STOP = 2;
    public const int MPV_END_FILE_REASON_QUIT = 3;
    public const int MPV_END_FILE_REASON_ERROR = 4;

    // mpv_render_param_type
    public const int MPV_RENDER_PARAM_INVALID = 0;
    public const int MPV_RENDER_PARAM_API_TYPE = 1;
    public const int MPV_RENDER_PARAM_OPENGL_INIT_PARAMS = 2;
    public const int MPV_RENDER_PARAM_OPENGL_FBO = 3;
    public const int MPV_RENDER_PARAM_FLIP_Y = 4;
    public const int MPV_RENDER_PARAM_BLOCK_FOR_TARGET_TIME = 12;
    public const int MPV_RENDER_PARAM_SW_SIZE = 17;
    public const int MPV_RENDER_PARAM_SW_FORMAT = 18;
    public const int MPV_RENDER_PARAM_SW_STRIDE = 19;
    public const int MPV_RENDER_PARAM_SW_POINTER = 20;

    public const ulong MPV_RENDER_UPDATE_FRAME = 1UL << 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void MpvWakeupCallbackFn(IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate IntPtr MpvGetProcAddressFn(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void MpvRenderUpdateFn(IntPtr ctx);

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventLogMessage
    {
        public IntPtr Prefix;
        public IntPtr Level;
        public IntPtr Text;
        public int LogLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventProperty
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventStartFile
    {
        public long PlaylistEntryId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventEndFile
    {
        public int Reason;
        public int Error;
        public long PlaylistEntryId;
        public long PlaylistInsertId;
        public int PlaylistInsertNumEntries;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvRenderParam
    {
        public int Type;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvOpenGlInitParams
    {
        public IntPtr GetProcAddress;
        public IntPtr GetProcAddressCtx;
        public IntPtr ExtraExts;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvOpenGlFbo
    {
        public int Fbo;
        public int Width;
        public int Height;
        public int InternalFormat;
    }

    public static void EnsureLoaded()
    {
        lock (LoadLock)
        {
            if (!resolverRegistered)
            {
                NativeLibrary.SetDllImportResolver(typeof(MpvNative).Assembly, ResolveNativeLibrary);
                resolverRegistered = true;
            }

            if (loadedHandle == IntPtr.Zero)
            {
                foreach (var candidate in CandidateLibraryNames)
                {
                    if (NativeLibrary.TryLoad(candidate, typeof(MpvNative).Assembly, null, out var handle))
                    {
                        loadedHandle = handle;
                        break;
                    }
                }
            }

            if (loadedHandle == IntPtr.Zero)
            {
                throw new DllNotFoundException(
                    "Could not load libmpv (tried libmpv.so.2, libmpv.so.1, libmpv.so).");
            }

            if (!localeConfigured)
            {
                // libmpv requires LC_NUMERIC="C" before mpv_create().
                try
                {
                    setlocale(LC_NUMERIC, "C");
                }
                catch
                {
                    // Ignore if libc setlocale cannot be invoked; mpv_create will report any locale error.
                }
                localeConfigured = true;
            }
        }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != LibMpvName)
            return IntPtr.Zero;

        lock (LoadLock)
        {
            if (loadedHandle != IntPtr.Zero)
                return loadedHandle;

            foreach (var candidate in CandidateLibraryNames)
            {
                if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out var handle))
                {
                    loadedHandle = handle;
                    return handle;
                }
            }
        }

        return IntPtr.Zero;
    }

    [DllImport(LibCName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr setlocale(int category, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_create();

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(IntPtr ctx);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_error_string(int error);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format,
        void* data);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format,
        void* data);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_get_property_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(IntPtr data);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(
        IntPtr ctx,
        ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int format);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_request_log_messages(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(IntPtr ctx, IntPtr* args);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern MpvEvent* mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_set_wakeup_callback(IntPtr ctx, IntPtr callback, IntPtr callbackCtx);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_create(
        out IntPtr res,
        IntPtr mpv,
        MpvRenderParam* parameters);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_set_update_callback(
        IntPtr ctx,
        IntPtr callback,
        IntPtr callbackCtx);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong mpv_render_context_update(IntPtr ctx);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_render(IntPtr ctx, MpvRenderParam* parameters);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_report_swap(IntPtr ctx);

    [DllImport(LibMpvName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_free(IntPtr ctx);

    public static string GetErrorString(int error)
    {
        var ptr = mpv_error_string(error);
        return ptr == IntPtr.Zero ? $"mpv error {error}" : Marshal.PtrToStringUTF8(ptr) ?? $"mpv error {error}";
    }

    public static string? GetPropertyString(IntPtr mpv, string name)
    {
        if (mpv == IntPtr.Zero) return null;
        var ptr = mpv_get_property_string(mpv, name);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUTF8(ptr);
        }
        finally
        {
            mpv_free(ptr);
        }
    }

    public static bool TryGetDouble(IntPtr mpv, string name, out double value)
    {
        double result = 0;
        if (mpv != IntPtr.Zero && mpv_get_property(mpv, name, MPV_FORMAT_DOUBLE, &result) >= 0)
        {
            value = result;
            return true;
        }
        value = 0;
        return false;
    }

    public static bool TryGetInt64(IntPtr mpv, string name, out long value)
    {
        long result = 0;
        if (mpv != IntPtr.Zero && mpv_get_property(mpv, name, MPV_FORMAT_INT64, &result) >= 0)
        {
            value = result;
            return true;
        }
        value = 0;
        return false;
    }

    public static int SetFlag(IntPtr mpv, string name, bool value)
    {
        if (mpv == IntPtr.Zero) return -1;
        int flag = value ? 1 : 0;
        return mpv_set_property(mpv, name, MPV_FORMAT_FLAG, &flag);
    }

    public static int SetDouble(IntPtr mpv, string name, double value)
    {
        if (mpv == IntPtr.Zero) return -1;
        return mpv_set_property(mpv, name, MPV_FORMAT_DOUBLE, &value);
    }

    public static int Command(IntPtr mpv, params string[] args)
    {
        if (mpv == IntPtr.Zero) return -1;
        var utf8Ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++)
                utf8Ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            utf8Ptrs[args.Length] = IntPtr.Zero;
            fixed (IntPtr* pArgs = utf8Ptrs)
            {
                return mpv_command(mpv, pArgs);
            }
        }
        finally
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (utf8Ptrs[i] != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(utf8Ptrs[i]);
            }
        }
    }
}
