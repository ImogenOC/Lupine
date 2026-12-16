using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Lidgren.Network;
using Prometheus; // Lupine: encryption channel waits
using Stopwatch = System.Diagnostics.Stopwatch; // Lupine

namespace Robust.Shared.Network;

public sealed partial class NetManager
{
    // Lupine: an ordered send whose player's encryption channel is full (net.encryption_thread_channel_size) blocks the
    // sending thread, usually the main thread, until the channel's reader gets a thread-pool thread. These count it.
    private static readonly Counter EncryptChannelWaits = Metrics.CreateCounter(
        "robust_net_encrypt_channel_waits_total",
        "Ordered sends that waited because a player's encryption channel was full");

    private static readonly Counter EncryptChannelWaitSeconds = Metrics.CreateCounter(
        "robust_net_encrypt_channel_wait_seconds_total",
        "Time the sending thread spent waiting on a full encryption channel");

    // Encryption is relatively expensive, so we want to not do it on the main thread.
    // We can't *just* thread pool everything though, because most messages still require strict ordering guarantees.
    // For this reason, we create an "encryption channel" per player and use that to do encryption of ordered messages.

    private void SetupEncryptionChannel(NetChannel netChannel)
    {
        if (!_config.GetCVar(CVars.NetEncryptionThread))
            return;

        // We create the encryption channel even if the channel isn't encrypted.
        // This is to ensure consistency of behavior between local testing and production scenarios.

        var channel = Channel.CreateBounded<EncryptChannelItem>(
            new BoundedChannelOptions(_config.GetCVar(CVars.NetEncryptionThreadChannelSize))
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });

        netChannel.EncryptionChannel = channel.Writer;
        netChannel.EncryptionChannelTask = Task.Run(async () =>
        {
            await EncryptionThread(channel.Reader, netChannel);
        });
    }

    private async Task EncryptionThread(ChannelReader<EncryptChannelItem> itemChannel, NetChannel netChannel)
    {
        await foreach (var item in itemChannel.ReadAllAsync())
        {
            try
            {
                CoreEncryptSendMessage(netChannel, item);
            }
            catch (Exception e)
            {
                _logger.Error($"Error while encrypting message for send on channel {netChannel}: {e}");
            }
        }
    }

    private void CoreSendMessage(
        NetChannel channel,
        NetMessage message)
    {
        CoreSendMessage(channel, message, null, 0);
    }

    /// <summary>
    /// Wolfgate: with <paramref name="payload"/> set, the message bytes were serialised once for a broadcast and are
    /// copied into this recipient's packet instead of being serialised again.
    /// </summary>
    private void CoreSendMessage(
        NetChannel channel,
        NetMessage message,
        byte[]? payload,
        int payloadBits)
    {
        if (!channel.IsConnected)
        {
            _logger.Error(
                $"Tried to send message \"{message}\" to disconnected channel {channel}\n{Environment.StackTrace}");
            return;
        }

        var packet = payload == null ? BuildMessage(message, channel) : BuildMessage(payload, payloadBits, channel);
        var method = message.DeliveryMethod;
        var seqChannel = message.SequenceChannel;

        LogSend(message, method, packet);
        _trafficStats?.RecordSend(message, packet.LengthBytes); // Wolfgate: net stats

        var item = new EncryptChannelItem
        {
            Message = packet,
            Method = method,
            SequenceChannel = seqChannel,
            Owner = this,
            RobustMessage = message,
        };

        // If the message is ordered, we have to send it to the encryption channel.
        if (method is NetDeliveryMethod.ReliableOrdered
            or NetDeliveryMethod.ReliableSequenced
            or NetDeliveryMethod.UnreliableSequenced)
        {
            if (channel.EncryptionChannel is { } encryptionChannel)
            {
                var task = encryptionChannel.WriteAsync(item);
                if (!task.IsCompletedSuccessfully)
                {
                    var waitStart = Stopwatch.GetTimestamp(); // Lupine: encryption channel waits
                    task.AsTask().Wait();
                    EncryptChannelWaits.Inc(); // Lupine
                    EncryptChannelWaitSeconds.Inc(Stopwatch.GetElapsedTime(waitStart).TotalSeconds); // Lupine
                }
            }
            else
            {
                CoreEncryptSendMessage(channel, item);
            }
        }
        else
        {
            if (Environment.CurrentManagedThreadId == _mainThreadId)
            {
                ThreadPool.UnsafeQueueUserWorkItem(
                    static state => CoreEncryptSendMessage(state.channel, state.item),
                    new
                    {
                        channel, item
                    },
                    preferLocal: true);
            }
            else
            {
                CoreEncryptSendMessage(channel, item);
            }
        }
    }

    private static void CoreEncryptSendMessage(NetChannel channel, EncryptChannelItem item)
    {
        channel.Encryption?.Encrypt(item.Message);

        var result = channel.Connection.Peer.SendMessage(item.Message, channel.Connection, item.Method, item.SequenceChannel);
        if (result is not (NetSendResult.Sent or NetSendResult.Queued))
        {
            // Logging stack trace here won't be useful as it'll likely be thread pooled on production scenarios.
            item.Owner._logger.Warning(
                $"Failed to send message {item.RobustMessage} to {channel} via Lidgren: {result}");
        }
    }

    private struct EncryptChannelItem
    {
        public required NetOutgoingMessage Message;
        public required NetDeliveryMethod Method;
        public required int SequenceChannel;
        public required NetMessage RobustMessage;
        public required NetManager Owner;
    }
}
