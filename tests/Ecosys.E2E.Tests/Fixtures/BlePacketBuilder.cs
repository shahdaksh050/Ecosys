using System.Buffers.Binary;
using System.Text;

namespace Ecosys.E2E.Tests.Fixtures;

public enum AncsEventId : byte
{
    NotificationAdded = 0x00,
    NotificationModified = 0x01,
    NotificationRemoved = 0x02
}

[Flags]
public enum AncsEventFlags : byte
{
    None = 0x00,
    Silent = 0x01,
    Important = 0x02,
    PreExisting = 0x04,
    PositiveAction = 0x08,
    NegativeAction = 0x10
}

public enum AncsCategoryId : byte
{
    Other = 0,
    IncomingCall = 1,
    MissedCall = 2,
    Voicemail = 3,
    Social = 4,
    Schedule = 5,
    Email = 6,
    News = 7,
    HealthAndFitness = 8,
    BusinessAndFinance = 9,
    Location = 10,
    Entertainment = 11
}

public enum AncsCommandId : byte
{
    GetNotificationAttributes = 0x00,
    GetAppAttributes = 0x01,
    PerformNotificationAction = 0x02
}

public enum AncsNotificationAttributeId : byte
{
    AppIdentifier = 0,
    Title = 1,
    Subtitle = 2,
    Message = 3,
    MessageSize = 4,
    Date = 5,
    PositiveActionLabel = 6,
    NegativeActionLabel = 7
}

public enum AncsActionId : byte
{
    Positive = 0x00,
    Negative = 0x01
}

[Flags]
public enum HidModifiers : byte
{
    None = 0x00,
    LeftCtrl = 0x01,
    LeftShift = 0x02,
    LeftAlt = 0x04,
    LeftGui = 0x08,
    RightCtrl = 0x10,
    RightShift = 0x20,
    RightAlt = 0x40,
    RightGui = 0x80
}

[Flags]
public enum HidMouseButtons : byte
{
    None = 0x00,
    Left = 0x01,
    Right = 0x02,
    Middle = 0x04,
    Back = 0x08,
    Forward = 0x10
}

public sealed record AncsNotificationEvent(
    AncsEventId EventId,
    AncsEventFlags Flags,
    AncsCategoryId CategoryId,
    byte CategoryCount,
    uint NotificationUid);

public sealed record AncsNotificationAttributesResponse(
    uint NotificationUid,
    IReadOnlyDictionary<AncsNotificationAttributeId, string> Attributes);

public sealed record AncsPerformActionCommand(
    uint NotificationUid,
    AncsActionId ActionId);

public sealed record HogpKeyboardReport(
    HidModifiers Modifiers,
    byte Reserved,
    IReadOnlyList<byte> KeyCodes);

public sealed record HogpMouseReport(
    HidMouseButtons Buttons,
    sbyte DeltaX,
    sbyte DeltaY,
    sbyte Wheel);

public static class BlePacketBuilder
{
    // Contract 5: Apple ANCS GATT Service & Characteristics
    public static readonly Guid AncsServiceUuid = Guid.Parse("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
    public static readonly Guid AncsNotificationSourceUuid = Guid.Parse("9FBF120D-6301-42D9-8C58-25E699A21DBD");
    public static readonly Guid AncsControlPointUuid = Guid.Parse("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
    public static readonly Guid AncsDataSourceUuid = Guid.Parse("22EAC6E9-29D6-4BB5-BE44-B36ACE7C7BFB");

    // Contract 5: BLE HOGP (0x1812) GATT Service & Standard Characteristics
    public const ushort HogpShortServiceUuid = 0x1812;
    public static readonly Guid HogpServiceUuid = Guid.Parse("00001812-0000-1000-8000-00805F9B34FB");
    public static readonly Guid HogpHidInformationUuid = Guid.Parse("00002A4A-0000-1000-8000-00805F9B34FB");
    public static readonly Guid HogpReportMapUuid = Guid.Parse("00002A4B-0000-1000-8000-00805F9B34FB");
    public static readonly Guid HogpHidControlPointUuid = Guid.Parse("00002A4C-0000-1000-8000-00805F9B34FB");
    public static readonly Guid HogpReportUuid = Guid.Parse("00002A4D-0000-1000-8000-00805F9B34FB");

    public const int NotificationSourceLengthBytes = 8;
    public const int PerformActionLengthBytes = 6;
    public const int DefaultBleMtuPayloadBytes = 20;

    public const int HogpKeyboardInputReportBytes = 8;
    public const int HogpKeyboardLedOutputReportBytes = 1;
    public const int HogpMouseReportBytes = 4;
    public const int HogpConsumerReportBytes = 2;

    public static byte[] BuildNotificationSource(
        AncsEventId eventId,
        AncsEventFlags flags,
        AncsCategoryId categoryId,
        byte categoryCount,
        uint notificationUid)
    {
        byte[] packet = new byte[NotificationSourceLengthBytes];
        packet[0] = (byte)eventId;
        packet[1] = (byte)flags;
        packet[2] = (byte)categoryId;
        packet[3] = categoryCount;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), notificationUid);
        return packet;
    }

    public static AncsNotificationEvent ParseNotificationSource(ReadOnlySpan<byte> data)
    {
        if (data.Length != NotificationSourceLengthBytes)
        {
            throw new ArgumentException(
                $"ANCS Notification Source packet must be exactly {NotificationSourceLengthBytes} bytes, got {data.Length}.",
                nameof(data));
        }

        return new AncsNotificationEvent(
            (AncsEventId)data[0],
            (AncsEventFlags)data[1],
            (AncsCategoryId)data[2],
            data[3],
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)));
    }

    public static byte[] BuildGetNotificationAttributesRequest(
        uint notificationUid,
        params (AncsNotificationAttributeId AttributeId, ushort? MaxLength)[] attributes)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)AncsCommandId.GetNotificationAttributes);

        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, notificationUid);
        ms.Write(u32);

        Span<byte> u16 = stackalloc byte[2];
        foreach ((AncsNotificationAttributeId attrId, ushort? maxLen) in attributes)
        {
            ms.WriteByte((byte)attrId);
            if (RequiresMaxLength(attrId))
            {
                ushort resolvedMax = maxLen ?? 256;
                BinaryPrimitives.WriteUInt16LittleEndian(u16, resolvedMax);
                ms.Write(u16);
            }
        }

        return ms.ToArray();
    }

    public static byte[] BuildDataSourceNotificationAttributes(
        uint notificationUid,
        IEnumerable<(AncsNotificationAttributeId AttributeId, string Value)> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);

        using var ms = new MemoryStream();
        ms.WriteByte((byte)AncsCommandId.GetNotificationAttributes);

        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, notificationUid);
        ms.Write(u32);

        Span<byte> u16 = stackalloc byte[2];
        foreach ((AncsNotificationAttributeId attrId, string value) in attributes)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value ?? string.Empty);
            if (utf8.Length > ushort.MaxValue)
            {
                throw new ArgumentException($"ANCS attribute {attrId} exceeds {ushort.MaxValue} UTF-8 bytes.");
            }

            ms.WriteByte((byte)attrId);
            BinaryPrimitives.WriteUInt16LittleEndian(u16, (ushort)utf8.Length);
            ms.Write(u16);
            ms.Write(utf8);
        }

        return ms.ToArray();
    }

    public static AncsNotificationAttributesResponse ParseDataSourceNotificationAttributes(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5)
        {
            throw new ArgumentException("ANCS Data Source payload too short.", nameof(payload));
        }

        if (payload[0] != (byte)AncsCommandId.GetNotificationAttributes)
        {
            throw new ArgumentException($"Unexpected ANCS Data Source CommandID 0x{payload[0]:X2}.", nameof(payload));
        }

        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4));
        var attrs = new Dictionary<AncsNotificationAttributeId, string>();
        int offset = 5;

        while (offset < payload.Length)
        {
            if (offset + 3 > payload.Length)
            {
                throw new InvalidDataException("Truncated ANCS TLV attribute header.");
            }

            var attrId = (AncsNotificationAttributeId)payload[offset];
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset + 1, 2));
            offset += 3;

            if (offset + len > payload.Length)
            {
                throw new InvalidDataException(
                    $"Truncated ANCS TLV attribute value for {attrId}: expected {len} bytes, remaining {payload.Length - offset}.");
            }

            attrs[attrId] = Encoding.UTF8.GetString(payload.Slice(offset, len));
            offset += len;
        }

        return new AncsNotificationAttributesResponse(uid, attrs);
    }

    public static IReadOnlyList<byte[]> SplitForBleMtu(
        ReadOnlySpan<byte> payload,
        int mtuPayloadBytes = DefaultBleMtuPayloadBytes)
    {
        if (mtuPayloadBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(mtuPayloadBytes), "MTU payload size must be positive.");
        }

        if (payload.IsEmpty)
        {
            return [];
        }

        var chunks = new List<byte[]>((payload.Length + mtuPayloadBytes - 1) / mtuPayloadBytes);
        for (int offset = 0; offset < payload.Length; offset += mtuPayloadBytes)
        {
            int count = Math.Min(mtuPayloadBytes, payload.Length - offset);
            chunks.Add(payload.Slice(offset, count).ToArray());
        }

        return chunks;
    }

    public static byte[] ReassembleFragments(IEnumerable<byte[]> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        using var ms = new MemoryStream();
        foreach (byte[] fragment in fragments)
        {
            if (fragment is { Length: > 0 })
            {
                ms.Write(fragment, 0, fragment.Length);
            }
        }

        return ms.ToArray();
    }

    public static byte[] BuildPerformNotificationAction(uint notificationUid, AncsActionId action)
    {
        byte[] packet = new byte[PerformActionLengthBytes];
        packet[0] = (byte)AncsCommandId.PerformNotificationAction;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(1, 4), notificationUid);
        packet[5] = (byte)action;
        return packet;
    }

    public static AncsPerformActionCommand ParsePerformNotificationAction(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PerformActionLengthBytes)
        {
            throw new ArgumentException(
                $"ANCS Control Point PerformNotificationAction packet must be {PerformActionLengthBytes} bytes, got {payload.Length}.",
                nameof(payload));
        }

        if (payload[0] != (byte)AncsCommandId.PerformNotificationAction)
        {
            throw new ArgumentException($"Expected CommandID 0x02, got 0x{payload[0]:X2}.", nameof(payload));
        }

        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4));
        byte rawAction = payload[5];
        if (rawAction is not (byte)AncsActionId.Positive and not (byte)AncsActionId.Negative)
        {
            throw new ArgumentException($"Invalid ANCS ActionID 0x{rawAction:X2}.", nameof(payload));
        }

        return new AncsPerformActionCommand(uid, (AncsActionId)rawAction);
    }

    public static byte[] EncodeKeyboardReport(HidModifiers modifiers, params byte[] keyCodes)
    {
        if (keyCodes.Length > 6)
        {
            throw new ArgumentException("Standard boot/HOGP 8-byte keyboard report supports at most 6 simultaneous key codes.", nameof(keyCodes));
        }

        byte[] report = new byte[HogpKeyboardInputReportBytes];
        report[0] = (byte)modifiers;
        report[1] = 0x00;
        for (int i = 0; i < keyCodes.Length; i++)
        {
            report[2 + i] = keyCodes[i];
        }

        return report;
    }

    public static HogpKeyboardReport DecodeKeyboardReport(ReadOnlySpan<byte> report)
    {
        if (report.Length != HogpKeyboardInputReportBytes)
        {
            throw new ArgumentException(
                $"HOGP Report ID 1 keyboard input report must be {HogpKeyboardInputReportBytes} bytes, got {report.Length}.",
                nameof(report));
        }

        return new HogpKeyboardReport(
            (HidModifiers)report[0],
            report[1],
            report.Slice(2, 6).ToArray());
    }

    public static byte[] EncodeKeyboardLedOutputReport(byte ledFlags) => [ledFlags];

    public static HidModifiers MapWindowsCtrlToAppleGui(HidModifiers windowsModifiers)
    {
        HidModifiers mapped = windowsModifiers & ~(HidModifiers.LeftCtrl | HidModifiers.RightCtrl);
        if ((windowsModifiers & HidModifiers.LeftCtrl) != 0)
        {
            mapped |= HidModifiers.LeftGui;
        }

        if ((windowsModifiers & HidModifiers.RightCtrl) != 0)
        {
            mapped |= HidModifiers.RightGui;
        }

        return mapped;
    }

    public static byte[] EncodeMouseReport(HidMouseButtons buttons, sbyte dx, sbyte dy, sbyte wheel)
    {
        return
        [
            (byte)buttons,
            unchecked((byte)dx),
            unchecked((byte)dy),
            unchecked((byte)wheel)
        ];
    }

    public static HogpMouseReport DecodeMouseReport(ReadOnlySpan<byte> report)
    {
        if (report.Length != HogpMouseReportBytes)
        {
            throw new ArgumentException(
                $"HOGP Report ID 2 mouse report must be {HogpMouseReportBytes} bytes, got {report.Length}.",
                nameof(report));
        }

        return new HogpMouseReport(
            (HidMouseButtons)report[0],
            unchecked((sbyte)report[1]),
            unchecked((sbyte)report[2]),
            unchecked((sbyte)report[3]));
    }

    public static byte[] EncodeConsumerReport(ushort usageCode)
    {
        byte[] report = new byte[HogpConsumerReportBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(report, usageCode);
        return report;
    }

    public static ushort DecodeConsumerReport(ReadOnlySpan<byte> report)
    {
        if (report.Length != HogpConsumerReportBytes)
        {
            throw new ArgumentException(
                $"HOGP Report ID 3 consumer control report must be {HogpConsumerReportBytes} bytes, got {report.Length}.",
                nameof(report));
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(report);
    }

    private static bool RequiresMaxLength(AncsNotificationAttributeId attributeId) =>
        attributeId is AncsNotificationAttributeId.Title
            or AncsNotificationAttributeId.Subtitle
            or AncsNotificationAttributeId.Message;
}
