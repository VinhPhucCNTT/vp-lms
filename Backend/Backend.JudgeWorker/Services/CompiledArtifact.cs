using System.Buffers.Binary;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;

namespace Backend.JudgeWorker.Services;

internal static class CompiledArtifact
{
    internal const string FileName = "program";
    internal const int FrameBytes = sizeof(uint);

    internal static ReadOnlyMemory<byte> Read(byte[] frame)
    {
        if (frame.Length < FrameBytes || frame.Length - FrameBytes > JudgeOptions.ArtifactBytes ||
            BinaryPrimitives.ReadUInt32BigEndian(frame) != frame.Length - FrameBytes)
            throw new JudgeInfrastructureException("The compiler artifact transfer was incomplete or invalid.");

        var artifact = frame.AsMemory(FrameBytes);
        if (!IsStaticX64Elf(artifact.Span))
            throw new JudgeInfrastructureException("The compiler artifact does not match the native executable format.");
        return artifact;
    }

    private static bool IsStaticX64Elf(ReadOnlySpan<byte> file)
    {
        const int elfHeader = 64;
        const int programHeader = 56;
        if (file.Length < elfHeader || file[0] != 0x7f || !file[1..4].SequenceEqual("ELF"u8) ||
            file[4] != 2 || file[5] != 1 || file[6] != 1 ||
            U16(file[16..]) != 2 || U16(file[18..]) != 62 || U32(file[20..]) != 1 ||
            U16(file[52..]) != elfHeader || U16(file[54..]) != programHeader)
            return false;

        var entry = U64(file[24..]);
        var offset = U64(file[32..]);
        var count = U16(file[56..]);
        if (count == 0 || offset < elfHeader || offset > (ulong)file.Length ||
            (ulong)(count * programHeader) > (ulong)file.Length - offset)
            return false;

        var executableEntry = false;
        for (var index = 0; index < count; index++)
        {
            var segment = file.Slice((int)offset + index * programHeader, programHeader);
            var type = U32(segment);
            if (type is 2 or 3) // PT_DYNAMIC or PT_INTERP
                return false;
            if (type != 1) // PT_LOAD
                continue;
            var flags = U32(segment[4..]);
            var start = U64(segment[8..]);
            var address = U64(segment[16..]);
            var size = U64(segment[32..]);
            if (start > (ulong)file.Length || size > (ulong)file.Length - start || size > U64(segment[40..]))
                return false;
            executableEntry |= (flags & 1) != 0 && entry >= address && entry - address < size;
        }
        return executableEntry;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    private static ulong U64(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt64LittleEndian(bytes);
}
