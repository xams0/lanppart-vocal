using System.Buffers.Binary;

namespace LanppartVocal.Net;

/// <summary>
/// En-tête binaire de 16 octets des paquets UDP voix/ping/chat.
///  0  u16  magic "LV"
///  2  u8   version
///  3  u8   type
///  4  u32  id expéditeur
///  8  u32  numéro de séquence
/// 12  u8   codec
/// 13  u8   flags (bit0 = début de prise de parole)
/// 14  u16  nombre d'échantillons (voix)
/// 16  ...  charge utile
/// </summary>
public static class Proto
{
    public const ushort Magic = 0x564C;
    public const byte Version = 1;
    public const int HeaderSize = 16;

    public const byte TypeVoice = 1;
    public const byte TypePing = 2;
    public const byte TypePong = 3;
    public const byte TypeChat = 4;   // 1.0 - 1.2 : #général uniquement
    public const byte TypeChat2 = 5;  // 1.3+ : salon + image

    public const byte CodecPcm16 = 0;
    public const byte CodecOpus = 1;

    public const byte FlagStart = 1;

    public static void WriteHeader(Span<byte> b, byte type, uint sender, uint seq, byte codec = 0, byte flags = 0, ushort samples = 0)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(b, Magic);
        b[2] = Version;
        b[3] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(b[4..], sender);
        BinaryPrimitives.WriteUInt32LittleEndian(b[8..], seq);
        b[12] = codec;
        b[13] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(b[14..], samples);
    }

    public readonly ref struct Header
    {
        public readonly byte Type;
        public readonly uint Sender;
        public readonly uint Seq;
        public readonly byte Codec;
        public readonly byte Flags;
        public readonly ushort Samples;
        public readonly ReadOnlySpan<byte> Payload;

        public Header(ReadOnlySpan<byte> b)
        {
            Type = b[3];
            Sender = BinaryPrimitives.ReadUInt32LittleEndian(b[4..]);
            Seq = BinaryPrimitives.ReadUInt32LittleEndian(b[8..]);
            Codec = b[12];
            Flags = b[13];
            Samples = BinaryPrimitives.ReadUInt16LittleEndian(b[14..]);
            Payload = b[HeaderSize..];
        }
    }

    public static bool IsValid(ReadOnlySpan<byte> b) =>
        b.Length >= HeaderSize && BinaryPrimitives.ReadUInt16LittleEndian(b) == Magic && b[2] == Version;
}
