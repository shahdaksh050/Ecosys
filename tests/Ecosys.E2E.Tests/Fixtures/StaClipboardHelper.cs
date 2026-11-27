using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Ecosys.E2E.Tests.Fixtures;

public sealed class ClipboardRestoreScope : IDisposable
{
    private readonly string? _previousText;
    private readonly byte[]? _previousPng;
    private bool _disposed;

    internal ClipboardRestoreScope(string? previousText, byte[]? previousPng)
    {
        _previousText = previousText;
        _previousPng = previousPng;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_previousPng is { Length: > 0 })
            {
                StaClipboardHelper.SetPngBytes(_previousPng);
            }
            else if (_previousText is not null)
            {
                StaClipboardHelper.SetUnicodeText(_previousText);
            }
            else
            {
                StaClipboardHelper.Clear();
            }
        }
        catch
        {
            // Best-effort clipboard restore on test teardown
        }
    }
}

public static class StaClipboardHelper
{
    public const uint CfUnicodeText = 13u;
    private const uint GmemMoveable = 0x0002u;
    private const uint GmemZeroInit = 0x0040u;
    private const int DefaultMaxOpenRetries = 20;
    private const int RetryDelayMs = 25;

    private static readonly Lazy<uint> PngFormatId = new(() => RegisterFormat("PNG"));

    public static uint PngFormat => PngFormatId.Value;

    public static T RunOnSta<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return action();
        }

        T? result = default;
        Exception? captured = null;

        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        })
        {
            IsBackground = true,
            Name = "EcosysE2E-ClipboardSTA"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }

        return result!;
    }

    public static void RunOnSta(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        RunOnSta(() =>
        {
            action();
            return true;
        });
    }

    public static uint RegisterFormat(string formatName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formatName);
        uint format = RegisterClipboardFormatW(formatName);
        if (format == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to register clipboard format '{formatName}'.");
        }

        return format;
    }

    public static uint GetSequenceNumber() => GetClipboardSequenceNumber();

    public static ClipboardRestoreScope CaptureRestoreScope()
    {
        string? text = GetUnicodeText();
        byte[]? png = text is null ? GetPngBytes() : null;
        return new ClipboardRestoreScope(text, png);
    }

    public static void Clear()
    {
        RunOnSta(() =>
        {
            WithOpenClipboard(() =>
            {
                if (!EmptyClipboard())
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "EmptyClipboard failed.");
                }
            });
        });
    }

    public static void SetUnicodeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        RunOnSta(() =>
        {
            WithOpenClipboard(() =>
            {
                if (!EmptyClipboard())
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "EmptyClipboard failed.");
                }

                char[] chars = text.ToCharArray();
                nuint byteCount = (nuint)((chars.Length + 1) * sizeof(char));
                IntPtr hMem = GlobalAlloc(GmemMoveable | GmemZeroInit, byteCount);
                if (hMem == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalAlloc failed for Unicode text.");
                }

                bool transferredToClipboard = false;
                try
                {
                    IntPtr lockedPtr = GlobalLock(hMem);
                    if (lockedPtr == IntPtr.Zero)
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock failed for Unicode text.");
                    }

                    try
                    {
                        if (chars.Length > 0)
                        {
                            Marshal.Copy(chars, 0, lockedPtr, chars.Length);
                        }
                    }
                    finally
                    {
                        GlobalUnlock(hMem);
                    }

                    if (SetClipboardData(CfUnicodeText, hMem) == IntPtr.Zero)
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetClipboardData(CF_UNICODETEXT) failed.");
                    }

                    transferredToClipboard = true;
                }
                finally
                {
                    if (!transferredToClipboard)
                    {
                        GlobalFree(hMem);
                    }
                }
            });
        });
    }

    public static string? GetUnicodeText()
    {
        return RunOnSta(() =>
        {
            if (!IsClipboardFormatAvailable(CfUnicodeText))
            {
                return null;
            }

            string? result = null;
            WithOpenClipboard(() =>
            {
                if (!IsClipboardFormatAvailable(CfUnicodeText))
                {
                    result = null;
                    return;
                }

                IntPtr handle = GetClipboardData(CfUnicodeText);
                if (handle == IntPtr.Zero)
                {
                    result = null;
                    return;
                }

                IntPtr lockedPtr = GlobalLock(handle);
                if (lockedPtr == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock failed reading CF_UNICODETEXT.");
                }

                try
                {
                    result = Marshal.PtrToStringUni(lockedPtr);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            });

            return result;
        });
    }

    public static void SetPngBytes(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("PNG payload cannot be empty.", nameof(pngBytes));
        }

        RunOnSta(() =>
        {
            uint pngFormat = PngFormat;
            WithOpenClipboard(() =>
            {
                if (!EmptyClipboard())
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "EmptyClipboard failed.");
                }

                IntPtr hMem = GlobalAlloc(GmemMoveable, (nuint)pngBytes.Length);
                if (hMem == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalAlloc failed for PNG bytes.");
                }

                bool transferredToClipboard = false;
                try
                {
                    IntPtr lockedPtr = GlobalLock(hMem);
                    if (lockedPtr == IntPtr.Zero)
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock failed for PNG bytes.");
                    }

                    try
                    {
                        Marshal.Copy(pngBytes, 0, lockedPtr, pngBytes.Length);
                    }
                    finally
                    {
                        GlobalUnlock(hMem);
                    }

                    if (SetClipboardData(pngFormat, hMem) == IntPtr.Zero)
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetClipboardData(PNG) failed.");
                    }

                    transferredToClipboard = true;
                }
                finally
                {
                    if (!transferredToClipboard)
                    {
                        GlobalFree(hMem);
                    }
                }
            });
        });
    }

    public static byte[]? GetPngBytes()
    {
        return RunOnSta(() =>
        {
            uint pngFormat = PngFormat;
            if (!IsClipboardFormatAvailable(pngFormat))
            {
                return null;
            }

            byte[]? bytes = null;
            WithOpenClipboard(() =>
            {
                if (!IsClipboardFormatAvailable(pngFormat))
                {
                    bytes = null;
                    return;
                }

                IntPtr handle = GetClipboardData(pngFormat);
                if (handle == IntPtr.Zero)
                {
                    bytes = null;
                    return;
                }

                nuint size = GlobalSize(handle);
                if (size == 0 || size > int.MaxValue)
                {
                    bytes = null;
                    return;
                }

                IntPtr lockedPtr = GlobalLock(handle);
                if (lockedPtr == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock failed reading PNG clipboard format.");
                }

                try
                {
                    bytes = new byte[(int)size];
                    Marshal.Copy(lockedPtr, bytes, 0, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            });

            return bytes;
        });
    }

    public static bool HasFormat(uint format) => IsClipboardFormatAvailable(format);

    public static bool HasNamedFormat(string formatName)
    {
        uint format = RegisterFormat(formatName);
        return IsClipboardFormatAvailable(format);
    }

    private static void WithOpenClipboard(Action action)
    {
        int lastError = 0;
        bool opened = false;

        for (int attempt = 0; attempt < DefaultMaxOpenRetries; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }

            lastError = Marshal.GetLastWin32Error();
            Thread.Sleep(RetryDelayMs);
        }

        if (!opened)
        {
            throw new Win32Exception(lastError, $"OpenClipboard failed after {DefaultMaxOpenRetries} attempts.");
        }

        try
        {
            action();
        }
        finally
        {
            CloseClipboard();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW([MarshalAs(UnmanagedType.LPWStr)] string lpszFormat);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint GlobalSize(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
