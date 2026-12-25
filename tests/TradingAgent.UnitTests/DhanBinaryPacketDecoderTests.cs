using System.Buffers.Binary;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Enums;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class DhanBinaryPacketDecoderTests
{
    [Fact]
    public void DecodeTickerPacket_ParsesLittleEndianFieldsAccurately()
    {
        var frame = new byte[16];
        frame[0] = (byte)DhanFeedResponseCode.Ticker;
        BinaryPrimitives.WriteInt16LittleEndian(frame.AsSpan(1, 2), 16);
        frame[3] = (byte)DhanExchangeSegment.NseFno;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4, 4), 42528);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(8, 4), 182.50f);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(12, 4), 1793072700);

        var ok = DhanBinaryPacketDecoder.TryDecodeSingle(frame, out var packet, out var consumed);

        Assert.True(ok);
        Assert.Equal(16, consumed);
        Assert.Equal(DhanFeedResponseCode.Ticker, packet.ResponseCode);
        Assert.Equal(DhanExchangeSegment.NseFno, packet.ExchangeSegment);
        Assert.Equal(42528, packet.SecurityId);
        Assert.NotNull(packet.Tick);
        Assert.Equal(182.50m, packet.Tick!.Ltp);
    }

    [Fact]
    public void DecodeFullPacket_ParsesVolumeOiAndBestBidAsk()
    {
        var frame = new byte[162];
        frame[0] = (byte)DhanFeedResponseCode.Full;
        BinaryPrimitives.WriteInt16LittleEndian(frame.AsSpan(1, 2), 162);
        frame[3] = (byte)DhanExchangeSegment.NseFno;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4, 4), 51234);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(8, 4), 25810.25f);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(14, 4), 1793072800);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(22, 4), 125000);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(34, 4), 6234500);
        // Depth level 1 @ offset 62: BidPrice +12, AskPrice +16
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(62 + 12, 4), 25810.00f);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(62 + 16, 4), 25810.50f);

        var ok = DhanBinaryPacketDecoder.TryDecodeSingle(frame, out var packet, out var consumed);

        Assert.True(ok);
        Assert.Equal(162, consumed);
        Assert.Equal(125000, packet.Tick!.Volume);
        Assert.Equal(6234500, packet.Tick.OpenInterest);
        Assert.Equal(25810.00m, packet.Tick.Bid);
        Assert.Equal(25810.50m, packet.Tick.Ask);
    }

    [Fact]
    public void DecodeDisconnectPacket_ReturnsReasonCode()
    {
        var frame = new byte[10];
        frame[0] = (byte)DhanFeedResponseCode.Disconnect;
        BinaryPrimitives.WriteInt16LittleEndian(frame.AsSpan(1, 2), 10);
        BinaryPrimitives.WriteInt16LittleEndian(frame.AsSpan(8, 2), 805);

        var packets = DhanBinaryPacketDecoder.DecodeFrame(frame);
        Assert.Single(packets);
        Assert.Equal((short)805, packets[0].DisconnectCode);
    }

    [Fact]
    public void DecodeShortFrame_ReturnsFalseSafely()
    {
        var ok = DhanBinaryPacketDecoder.TryDecodeSingle(new byte[] { 2, 16, 0 }, out _, out var consumed);
        Assert.False(ok);
        Assert.Equal(0, consumed);
    }
}
