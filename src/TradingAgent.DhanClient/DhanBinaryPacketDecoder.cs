using System.Buffers.Binary;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Models;

namespace TradingAgent.DhanClient;

public enum DhanFeedResponseCode : byte
{
    Ticker = 2,
    Quote = 4,
    OpenInterest = 5,
    PreviousClose = 6,
    Full = 8,
    Disconnect = 50
}

public readonly record struct DecodedFeedPacket(
    DhanFeedResponseCode ResponseCode,
    DhanExchangeSegment ExchangeSegment,
    int SecurityId,
    Tick? Tick,
    long? OpenInterestUpdate,
    decimal? PreviousClose,
    short? DisconnectCode);

/// <summary>
/// Zero-allocation Little-Endian binary decoder for DhanHQ v2 Live Market Feed frames.
/// </summary>
public static class DhanBinaryPacketDecoder
{
    public const int HeaderLength = 8;
    public const int TickerPacketLength = 16;
    public const int PrevClosePacketLength = 16;
    public const int OiPacketLength = 12;
    public const int QuotePacketLength = 50;
    public const int FullPacketLength = 162;
    public const int DisconnectPacketLength = 10;

    public static bool TryDecodeSingle(ReadOnlySpan<byte> frame, out DecodedFeedPacket packet, out int bytesConsumed)
    {
        packet = default;
        bytesConsumed = 0;

        if (frame.Length < HeaderLength)
        {
            return false;
        }

        var responseCode = (DhanFeedResponseCode)frame[0];
        var declaredLength = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(1, 2));
        var segment = (DhanExchangeSegment)frame[3];
        var securityId = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(4, 4));

        var effectiveLength = declaredLength >= HeaderLength && declaredLength <= frame.Length
            ? declaredLength
            : GetMinimumPacketLength(responseCode);

        if (effectiveLength <= 0 || frame.Length < effectiveLength)
        {
            return false;
        }

        var slice = frame[..effectiveLength];
        bytesConsumed = effectiveLength;

        switch (responseCode)
        {
            case DhanFeedResponseCode.Ticker when slice.Length >= TickerPacketLength:
            {
                var ltp = ToDecimalSafe(BinaryPrimitives.ReadSingleLittleEndian(slice.Slice(8, 4)));
                var lttEpoch = BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(12, 4));
                var tick = new Tick(
                    securityId.ToString(),
                    ltp,
                    0,
                    FromUnixSecondsSafe(lttEpoch),
                    0m,
                    0m,
                    0,
                    segment);
                packet = new DecodedFeedPacket(responseCode, segment, securityId, tick, null, null, null);
                return true;
            }

            case DhanFeedResponseCode.Quote when slice.Length >= QuotePacketLength:
            {
                var ltp = ToDecimalSafe(BinaryPrimitives.ReadSingleLittleEndian(slice.Slice(8, 4)));
                var lttEpoch = BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(14, 4));
                var volume = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(22, 4)));
                var tick = new Tick(
                    securityId.ToString(),
                    ltp,
                    volume,
                    FromUnixSecondsSafe(lttEpoch),
                    0m,
                    0m,
                    0,
                    segment);
                packet = new DecodedFeedPacket(responseCode, segment, securityId, tick, null, null, null);
                return true;
            }

            case DhanFeedResponseCode.Full when slice.Length >= FullPacketLength:
            {
                var ltp = ToDecimalSafe(BinaryPrimitives.ReadSingleLittleEndian(slice.Slice(8, 4)));
                var lttEpoch = BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(14, 4));
                var volume = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(22, 4)));
                var oi = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(34, 4)));
                // First market depth level starts at offset 62 (20 bytes):
                // +0 BidQty(i32), +4 AskQty(i32), +8 BidOrders(i16), +10 AskOrders(i16), +12 BidPrice(f32), +16 AskPrice(f32)
                var bid = ToDecimalSafe(BinaryPrimitives.ReadSingleLittleEndian(slice.Slice(62 + 12, 4)));
                var ask = ToDecimalSafe(BinaryPrimitives.ReadSingleLittleEndian(slice.Slice(62 + 16, 4)));

                var tick = new Tick(
                    securityId.ToString(),
                    ltp,
                    volume,
                    FromUnixSecondsSafe(lttEpoch),
                    bid,
                    ask,
                    oi,
                    segment);
                packet = new DecodedFeedPacket(responseCode, segment, securityId, tick, oi, null, null);
                return true;
            }

            case DhanFeedResponseCode.OpenInterest when slice.Length >= OiPacketLength:
            {
                var oi = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(8, 4)));
                packet = new DecodedFeedPacket(responseCode, segment, securityId, null, oi, null, null);
                return true;
            }

            case DhanFeedResponseCode.PreviousClose when slice.Length >= PrevClosePacketLength:
            {
                var prevClose = ToDecimalSafe(BinaryPrimitives.ReadSingleLittleEndian(slice.Slice(8, 4)));
                var prevOi = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(12, 4)));
                packet = new DecodedFeedPacket(responseCode, segment, securityId, null, prevOi, prevClose, null);
                return true;
            }

            case DhanFeedResponseCode.Disconnect when slice.Length >= DisconnectPacketLength:
            {
                var code = BinaryPrimitives.ReadInt16LittleEndian(slice.Slice(8, 2));
                packet = new DecodedFeedPacket(responseCode, segment, securityId, null, null, null, code);
                return true;
            }

            default:
                bytesConsumed = 0;
                return false;
        }
    }

    public static List<DecodedFeedPacket> DecodeFrame(ReadOnlySpan<byte> frame)
    {
        var results = new List<DecodedFeedPacket>(2);
        var offset = 0;
        while (offset < frame.Length)
        {
            if (!TryDecodeSingle(frame[offset..], out var packet, out var consumed) || consumed <= 0)
            {
                break;
            }
            results.Add(packet);
            offset += consumed;
        }
        return results;
    }

    private static int GetMinimumPacketLength(DhanFeedResponseCode code) => code switch
    {
        DhanFeedResponseCode.Ticker => TickerPacketLength,
        DhanFeedResponseCode.Quote => QuotePacketLength,
        DhanFeedResponseCode.OpenInterest => OiPacketLength,
        DhanFeedResponseCode.PreviousClose => PrevClosePacketLength,
        DhanFeedResponseCode.Full => FullPacketLength,
        DhanFeedResponseCode.Disconnect => DisconnectPacketLength,
        _ => -1
    };

    private static decimal ToDecimalSafe(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value)) return 0m;
        return Math.Round((decimal)value, 4, MidpointRounding.AwayFromZero);
    }

    private static DateTime FromUnixSecondsSafe(int epochSeconds)
    {
        if (epochSeconds <= 0) return DateTime.UtcNow;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(epochSeconds).UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.UtcNow;
        }
    }
}
