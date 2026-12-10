using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace HongChuangLink.Media;

public sealed record Nv12Frame(int Width, int Height, ReadOnlyMemory<byte> Pixels);

public sealed record H264StreamInspection(int TotalBytes, int NaluCount, int SpsCount, int PpsCount, int IdrCount,
    int NonIdrVclCount, int AccessUnitCount, int DecodedFrameCount, int Width, int Height, bool HasNonZeroLuma);

public static class MediaFoundationH264
{
    private static readonly Guid DecoderClass = new("62CE7E72-4C71-4D20-B15D-452831A87D9D");
    private const int InProcessServer = 1;
    private const int ApartmentAlreadyInitialized = unchecked((int)0x80010106);
    private const long FrameDuration = TimeSpan.TicksPerSecond / 30;

    private readonly record struct NaluRange(int Start, int HeaderOffset, int End);

    // M0 probe for a finite 30 fps Annex B stream, submitted one access unit at a time.
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<Nv12Frame> Decode(IReadOnlyList<byte[]> accessUnits)
    {
        ArgumentNullException.ThrowIfNull(accessUnits);
        if (accessUnits.Count == 0)
        {
            throw new ArgumentException("Provide at least one H.264 access unit.", nameof(accessUnits));
        }

        int apartment = CoInitializeEx(0, 0);
        if (apartment < 0 && apartment != ApartmentAlreadyInitialized)
        {
            Marshal.ThrowExceptionForHR(apartment);
        }

        try
        {
            MediaFactory.MFStartup(false).CheckError();
            try
            {
                return DecodeStream(accessUnits);
            }
            finally
            {
                MediaFactory.MFShutdown().CheckError();
            }
        }
        finally
        {
            if (apartment >= 0)
            {
                CoUninitialize();
            }
        }
    }

    /// <summary>
    /// Splits a raw Annex B byte stream into self-contained access units. Prefix NALUs (AUD, SEI, SPS, PPS)
    /// stay attached to the picture they precede, and each new picture starts a fresh unit. Start codes are
    /// preserved verbatim so the units can be submitted one at a time to a decoder.
    /// </summary>
    public static IReadOnlyList<byte[]> SplitAccessUnits(ReadOnlySpan<byte> annexB)
    {
        var nalus = ParseNalus(annexB);
        var units = new List<byte[]>();
        var current = new List<NaluRange>();
        var hasVcl = false;

        foreach (var range in nalus)
        {
            if (range.End <= range.HeaderOffset)
            {
                continue;
            }

            var type = annexB[range.HeaderOffset] & 0x1F;
            var isVcl = type is 1 or 2 or 3 or 4 or 5;
            var flush = type == 9 && current.Count > 0 ||
                (isVcl && hasVcl && StartsNewPicture(annexB, range)) ||
                (!isVcl && hasVcl);
            if (flush)
            {
                AppendUnit(units, annexB, current, hasVcl);
                current.Clear();
                hasVcl = false;
            }

            current.Add(range);
            if (isVcl)
            {
                hasVcl = true;
            }
        }

        AppendUnit(units, annexB, current, hasVcl);
        return units;
    }

    private static void AppendUnit(List<byte[]> units, ReadOnlySpan<byte> annexB, List<NaluRange> current,
        bool hasVcl)
    {
        if (!hasVcl || current.Count == 0)
        {
            return;
        }

        var total = 0;
        foreach (var range in current)
        {
            total += range.End - range.Start;
        }

        var unit = new byte[total];
        var offset = 0;
        foreach (var range in current)
        {
            var length = range.End - range.Start;
            annexB[range.Start..range.End].CopyTo(unit.AsSpan(offset));
            offset += length;
        }

        units.Add(unit);
    }

    [SupportedOSPlatform("windows")]
    public static H264StreamInspection InspectAnnexBStream(ReadOnlySpan<byte> annexB, int maxFramesToDecode = 60,
        string? firstFrameBmpPath = null)
    {
        var nalus = ParseNalus(annexB);
        var spsCount = 0;
        var ppsCount = 0;
        var idrCount = 0;
        var nonIdrVclCount = 0;
        foreach (var range in nalus)
        {
            if (range.End <= range.HeaderOffset)
            {
                continue;
            }

            switch (annexB[range.HeaderOffset] & 0x1F)
            {
                case 7:
                    spsCount++;
                    break;
                case 8:
                    ppsCount++;
                    break;
                case 5:
                    idrCount++;
                    break;
                case 1:
                    nonIdrVclCount++;
                    break;
            }
        }

        var accessUnits = SplitAccessUnits(annexB);
        var startIndex = 0;
        for (var index = 0; index < accessUnits.Count; index++)
        {
            if (AccessUnitContainsNaluType(accessUnits[index], 7) || AccessUnitContainsNaluType(accessUnits[index], 5))
            {
                startIndex = index;
                break;
            }
        }

        var limit = Math.Max(1, maxFramesToDecode);
        var selected = new List<byte[]>();
        for (var index = startIndex; index < accessUnits.Count && selected.Count < limit; index++)
        {
            selected.Add(accessUnits[index]);
        }

        IReadOnlyList<Nv12Frame> frames = selected.Count == 0 ? Array.Empty<Nv12Frame>() : Decode(selected);
        var hasNonZeroLuma = false;
        foreach (var frame in frames)
        {
            if (ContainsNonZeroLuma(frame))
            {
                hasNonZeroLuma = true;
                break;
            }
        }

        if (!string.IsNullOrEmpty(firstFrameBmpPath) && frames.Count > 0)
        {
            WriteBmp(firstFrameBmpPath, frames[0]);
        }

        return new H264StreamInspection(
            annexB.Length,
            nalus.Count,
            spsCount,
            ppsCount,
            idrCount,
            nonIdrVclCount,
            accessUnits.Count,
            frames.Count,
            frames.Count > 0 ? frames[0].Width : 0,
            frames.Count > 0 ? frames[0].Height : 0,
            hasNonZeroLuma);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<Nv12Frame> DecodeStream(IReadOnlyList<byte[]> accessUnits)
    {
        var interfaceId = typeof(IMFTransform).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(DecoderClass, 0, InProcessServer, interfaceId, out nint pointer));
        using var decoder = new IMFTransform(pointer);
        using var inputType = MediaFactory.MFCreateMediaType();
        inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
        inputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264).CheckError();
        decoder.SetInputType(0, inputType, 0);
        var dimensions = SelectNv12(decoder);
        var frames = new List<Nv12Frame>();

        decoder.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
        decoder.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
        try
        {
            for (int index = 0; index < accessUnits.Count; index++)
            {
                byte[] accessUnit = accessUnits[index];
                if (accessUnit is null || accessUnit.Length == 0)
                {
                    throw new ArgumentException("H.264 access units must contain data.", nameof(accessUnits));
                }

                using var buffer = MediaFactory.MFCreateMemoryBuffer(accessUnit.Length);
                buffer.Lock(out nint bytes, out _, out _);
                try
                {
                    Marshal.Copy(accessUnit, 0, bytes, accessUnit.Length);
                }
                finally
                {
                    buffer.Unlock();
                }
                buffer.CurrentLength = accessUnit.Length;
                using var sample = MediaFactory.MFCreateSample();
                sample.AddBuffer(buffer);
                sample.SampleTime = index * FrameDuration;
                sample.SampleDuration = FrameDuration;

                decoder.ProcessInput(0, sample, 0);
                ReadAvailableFrames(decoder, frames, ref dimensions);
            }

            decoder.ProcessMessage(TMessageType.MessageNotifyEndOfStream, 0);
            decoder.ProcessMessage(TMessageType.MessageCommandDrain, 0);
            ReadAvailableFrames(decoder, frames, ref dimensions);
        }
        finally
        {
            decoder.ProcessMessage(TMessageType.MessageNotifyEndStreaming, 0);
        }

        return frames.Count > 0 ? frames : throw new InvalidDataException("The H.264 input produced no frames.");
    }

    [SupportedOSPlatform("windows")]
    private static (int Width, int Height) SelectNv12(IMFTransform decoder)
    {
        for (int index = 0; ; index++)
        {
            using var type = decoder.GetOutputAvailableType(0, index);
            if (type.GetGUID(MediaTypeAttributeKeys.Subtype) != VideoFormatGuids.NV12)
            {
                continue;
            }

            decoder.SetOutputType(0, type, 0);
            ulong size = type.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            return (checked((int)(size >> 32)), checked((int)(size & uint.MaxValue)));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReadAvailableFrames(IMFTransform decoder, List<Nv12Frame> frames,
        ref (int Width, int Height) dimensions)
    {
        while (true)
        {
            var info = decoder.GetOutputStreamInfo(0);
            var flags = (OutputStreamInfoFlags)info.Flags;
            using var supplied = flags.HasFlag(OutputStreamInfoFlags.OutputStreamProvidesSamples) ||
                flags.HasFlag(OutputStreamInfoFlags.OutputStreamCanProvideSamples)
                ? null
                : MediaFactory.MFCreateSample();
            if (supplied is not null)
            {
                using var buffer = info.Alignment == 0
                    ? MediaFactory.MFCreateMemoryBuffer(info.Size)
                    : MediaFactory.MFCreateAlignedMemoryBuffer(info.Size, info.Alignment - 1);
                supplied.AddBuffer(buffer);
            }

            var output = new OutputDataBuffer { StreamID = 0, Sample = supplied };
            var result = decoder.ProcessOutput(ProcessOutputFlags.None, 1, ref output, out _);
            using var events = output.Events;
            using var returned = supplied is null ? output.Sample : null;
            if (result == ResultCode.TransformNeedMoreInput)
            {
                return;
            }
            if (result == ResultCode.TransformStreamChange)
            {
                dimensions = SelectNv12(decoder);
                continue;
            }

            result.CheckError();
            frames.Add(CopyFrame(output.Sample, dimensions.Width, dimensions.Height));
        }
    }

    [SupportedOSPlatform("windows")]
    private static Nv12Frame CopyFrame(IMFSample sample, int width, int height)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        using var image = buffer.QueryInterfaceOrNull<IMF2DBuffer>();
        byte[] pixels = new byte[checked(width * height * 3 / 2)];
        if (image is not null)
        {
            if (image.ContiguousLength == pixels.Length)
            {
                image.ContiguousCopyTo(pixels, pixels.Length);
            }
            else
            {
                CopyFrame2D(image, pixels, width, height);
            }
        }
        else
        {
            buffer.Lock(out nint bytes, out _, out int length);
            try
            {
                if (length < pixels.Length)
                {
                    throw new InvalidDataException("The decoder returned an NV12 buffer smaller than the frame.");
                }

                Marshal.Copy(bytes, pixels, 0, pixels.Length);
            }
            finally
            {
                buffer.Unlock();
            }
        }
        return new Nv12Frame(width, height, pixels);
    }

    [SupportedOSPlatform("windows")]
    private static void CopyFrame2D(IMF2DBuffer image, byte[] pixels, int width, int height)
    {
        image.Lock2D(out nint scanline0, out int pitch);
        try
        {
            if (pitch == 0)
            {
                throw new InvalidDataException("The decoder returned an NV12 surface without a stride.");
            }

            // Both planes stride by the same pitch; a negative pitch simply walks toward lower addresses.
            CopyPlane(scanline0, pitch, 0, height, width, pixels, 0);
            CopyPlane(scanline0, pitch, height, height / 2, width, pixels, width * height);
        }
        finally
        {
            image.Unlock2D();
        }
    }

    private static void CopyPlane(nint scanline0, int pitch, int firstRow, int rows, int width, byte[] pixels,
        int destination)
    {
        for (var row = 0; row < rows; row++)
        {
            var source = IntPtr.Add(scanline0, (firstRow + row) * pitch);
            Marshal.Copy(source, pixels, destination + row * width, width);
        }
    }

    private static bool ContainsNonZeroLuma(Nv12Frame frame)
    {
        var span = frame.Pixels.Span;
        var limit = Math.Min(frame.Width * frame.Height, span.Length);
        for (var index = 0; index < limit; index++)
        {
            if (span[index] != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteBmp(string path, Nv12Frame frame)
    {
        var width = frame.Width;
        var height = frame.Height;
        var stride = (width * 3 + 3) & ~3;
        var imageSize = checked(stride * height);
        var fileSize = checked(54 + imageSize);
        var bytes = new byte[fileSize];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), fileSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), -height);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(34), imageSize);

        var pixels = frame.Pixels.Span;
        var lumaLength = width * height;
        for (var y = 0; y < height; y++)
        {
            var rowStart = 54 + y * stride;
            var uvRow = lumaLength + (y / 2) * width;
            for (var x = 0; x < width; x++)
            {
                var luma = pixels[y * width + x];
                var uvIndex = uvRow + (x & ~1);
                byte u = 128;
                byte v = 128;
                if (uvIndex + 1 < pixels.Length)
                {
                    u = pixels[uvIndex];
                    v = pixels[uvIndex + 1];
                }

                YuvToBgr(luma, u, v, out var r, out var g, out var b);
                var target = rowStart + x * 3;
                bytes[target] = b;
                bytes[target + 1] = g;
                bytes[target + 2] = r;
            }
        }

        File.WriteAllBytes(path, bytes);
    }

    private static void YuvToBgr(byte luma, byte u, byte v, out byte r, out byte g, out byte b)
    {
        var c = luma - 16;
        var d = u - 128;
        var e = v - 128;
        r = ClampToByte((298 * c + 409 * e + 128) >> 8);
        g = ClampToByte((298 * c - 100 * d - 208 * e + 128) >> 8);
        b = ClampToByte((298 * c + 516 * d + 128) >> 8);
    }

    private static byte ClampToByte(int value) => (byte)Math.Clamp(value, 0, 255);

    private static bool AccessUnitContainsNaluType(byte[] accessUnit, int naluType)
    {
        foreach (var range in ParseNalus(accessUnit))
        {
            if (range.End > range.HeaderOffset && (accessUnit[range.HeaderOffset] & 0x1F) == naluType)
            {
                return true;
            }
        }

        return false;
    }

    private static List<NaluRange> ParseNalus(ReadOnlySpan<byte> data)
    {
        var result = new List<NaluRange>();
        var pendingStart = -1;
        var pendingHeader = 0;
        var position = 0;
        while (position + 3 <= data.Length)
        {
            if (data[position] == 0 && data[position + 1] == 0 && data[position + 2] == 1)
            {
                var start = position > 0 && data[position - 1] == 0 ? position - 1 : position;
                if (pendingStart >= 0)
                {
                    AddNalu(result, data, pendingStart, pendingHeader, start);
                }

                pendingStart = start;
                pendingHeader = position + 3;
                position += 3;
            }
            else
            {
                position++;
            }
        }

        if (pendingStart >= 0)
        {
            AddNalu(result, data, pendingStart, pendingHeader, data.Length);
        }

        return result;
    }

    private static void AddNalu(List<NaluRange> result, ReadOnlySpan<byte> data, int start, int header, int end)
    {
        while (end > header && data[end - 1] == 0)
        {
            end--;
        }

        if (end > header)
        {
            result.Add(new NaluRange(start, header, end));
        }
    }

    private static bool StartsNewPicture(ReadOnlySpan<byte> data, NaluRange range)
    {
        var firstMb = ReadUnsignedExpGolomb(data, range.HeaderOffset + 1, range.End);
        return firstMb <= 0;
    }

    private static int ReadUnsignedExpGolomb(ReadOnlySpan<byte> data, int start, int end)
    {
        var bitPosition = 0;
        var zeros = 0;
        while (true)
        {
            var byteIndex = start + (bitPosition >> 3);
            if (byteIndex >= end || zeros > 31)
            {
                return -1;
            }

            var bit = (data[byteIndex] >> (7 - (bitPosition & 7))) & 1;
            bitPosition++;
            if (bit == 0)
            {
                zeros++;
                continue;
            }

            break;
        }

        long remainder = 0;
        for (var index = 0; index < zeros; index++)
        {
            var byteIndex = start + (bitPosition >> 3);
            if (byteIndex >= end)
            {
                return -1;
            }

            var bit = (data[byteIndex] >> (7 - (bitPosition & 7))) & 1;
            bitPosition++;
            remainder = (remainder << 1) | (uint)bit;
        }

        var value = ((1L << zeros) - 1) + remainder;
        return value > int.MaxValue ? -1 : (int)value;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, int flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid classId, nint outer, int context, in Guid interfaceId,
        out nint instance);
}
