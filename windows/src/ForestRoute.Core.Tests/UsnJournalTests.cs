using System.Buffers.Binary;
using ForestRoute.Core.Scanning;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class UsnJournalTests
{
    private static byte[] Buffer(ushort version, long usn = 100)
    {
        int size = version == 2 ? 64 : 80;
        byte[] buffer = new byte[8 + size];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, 200);
        var record = buffer.AsSpan(8);
        BinaryPrimitives.WriteInt32LittleEndian(record, size);
        BinaryPrimitives.WriteUInt16LittleEndian(record[4..], version);
        BinaryPrimitives.WriteUInt64LittleEndian(record[8..], 11);
        BinaryPrimitives.WriteUInt64LittleEndian(record[(version == 2 ? 16 : 24)..], 22);
        if (version == 3) { BinaryPrimitives.WriteUInt64LittleEndian(record[16..], 33); BinaryPrimitives.WriteUInt64LittleEndian(record[32..], 44); }
        BinaryPrimitives.WriteInt64LittleEndian(record[(version == 2 ? 24 : 40)..], usn);
        BinaryPrimitives.WriteUInt32LittleEndian(record[(version == 2 ? 40 : 56)..], 0x2000);
        BinaryPrimitives.WriteUInt16LittleEndian(record[(version == 2 ? 56 : 72)..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(record[(version == 2 ? 58 : 74)..], (ushort)(version == 2 ? 60 : 76));
        return buffer;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Reads64And128BitIdentitiesAndBoundsToCapturedCheckpoint(ushort version)
    {
        List<UsnChange> changes = [];
        Assert.Equal(200, WindowsUsnJournal.ParseBuffer(Buffer(version), 100, 150, changes));
        Assert.Equal(new UsnChange(11, version == 3 ? 33UL : 0, 22, version == 3 ? 44UL : 0, 100, 0x2000), Assert.Single(changes));
        changes.Clear();
        WindowsUsnJournal.ParseBuffer(Buffer(version, 160), 100, 150, changes);
        Assert.Empty(changes);
    }

    [Fact]
    public void RejectsTruncatedUnsupportedAndMalformedRecords()
    {
        Assert.Throws<IOException>(() => WindowsUsnJournal.ParseBuffer([0], 100, 200, []));
        byte[] buffer = Buffer(2);
        Assert.Throws<IOException>(() => WindowsUsnJournal.ParseBuffer(buffer.AsSpan(0, buffer.Length - 1), 100, 200, []));
        buffer[12] = 4;
        Assert.Throws<IOException>(() => WindowsUsnJournal.ParseBuffer(buffer, 100, 200, []));
        buffer = Buffer(2); buffer[66] = 255;
        Assert.Throws<IOException>(() => WindowsUsnJournal.ParseBuffer(buffer, 100, 200, []));
        Assert.Throws<IOException>(() => WindowsUsnJournal.ParseBuffer(Buffer(2, 99), 100, 200, []));
    }
}
