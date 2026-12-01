using System.Net;
using System.Net.Sockets;

namespace First.Tests;

public class P2pRecoveryTests {
    [Fact]
    public async Task ReconnectingNode_RecoversMissedBlockByIndex() {
        var chainA = new BlockChain(difficulty: 1, singleThreaded: true, useGpu: false);
        var chainB = new BlockChain(difficulty: 1, singleThreaded: true, useGpu: false);

        var wallets = new WalletManager(new WalletService());
        var miner = wallets.Wallets.First(w => w.Name == "Alice");

        // Both nodes share block #1 before B goes offline
        Assert.True(chainA.MinePending(miner.Address).IsSuccess);
        Assert.True(chainB.TryAddBlock(chainA.GetBlockByIndex(1)!));

        // A mines #2 and #3 while B is disconnected
        Assert.True(chainA.MinePending(miner.Address).IsSuccess);
        Assert.True(chainA.MinePending(miner.Address).IsSuccess);
        Assert.Equal(3, chainA.Chain[^1].Index);
        Assert.Equal(1, chainB.Chain[^1].Index);

        var portA = GetFreePort();
        var portB = GetFreePort(exclude: portA);

        var p2pA = new P2pService(chainA, portA);
        var p2pB = new P2pService(chainB, portB);

        _ = p2pA.ListenAsync();
        _ = p2pB.ListenAsync();

        // Reconnect: B knows A again, A knows B so it can broadcast block #3
        p2pB.AddPeer(new Peer("127.0.0.1", portA));
        p2pA.AddPeer(new Peer("127.0.0.1", portB));

        // B receives #3 while still missing #2. It must detect the gap and
        // request block #2 by its index before accepting #3
        await p2pA.BroadcastBlockAsync(chainA.GetBlockByIndex(3)!);

        await WaitUntilAsync(() => chainB.Chain[^1].Index == 3, TimeSpan.FromSeconds(10));

        Assert.Equal(4, chainB.Chain.Count);
        Assert.Equal(3, chainB.Chain[^1].Index);
        Assert.Equal(chainA.GetBlockByIndex(2)!.Hash, chainB.GetBlockByIndex(2)!.Hash);
        Assert.Equal(
            chainA.Chain.Select(b => b.Hash),
            chainB.Chain.Select(b => b.Hash));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) {
        var deadline = DateTime.UtcNow + timeout;

        while (!condition()) {
            if (DateTime.UtcNow >= deadline) {
                Assert.Fail("Timed out waiting for the node to recover the missed block.");
            }

            await Task.Delay(25);
        }
    }

    private static int GetFreePort(int? exclude = null) {
        while (true) {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            if (port != exclude) return port;
        }
    }
}
