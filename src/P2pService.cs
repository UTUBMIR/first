using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace First {
    public record Peer(string Ip, int Port);
    public class P2pService {
        private readonly BlockChain _chain;
        private readonly TcpListener _listener;
        private int _port; // TODO: Remove? (in favor of direct port access from `_listener`) 

        private readonly List<Peer> _connectedPeers = new();
        public IReadOnlyList<Peer> ConnectedPeers => _connectedPeers.AsReadOnly();

        private enum MessageType {
            Block,
            Transaction,


            GetMempool,
            Mempool,

            GetChain,
            Chain,

            ExchangePeers,
            Peers
        }
        private record NetworkMessage(MessageType Type, JsonElement? Data = null);

        public P2pService(BlockChain chain, int port) {
            this._chain = chain;
            _listener = new TcpListener(IPAddress.Any, port);
            _port = port;
        }

        private async Task BroadcastAsync<T>(MessageType messageType, T data) {
            var message = new NetworkMessage(
                messageType,
                JsonSerializer.SerializeToElement(data)
            );

            var jsonMessage = JsonSerializer.Serialize(message);

            foreach (var peer in _connectedPeers) {
                try {
                    using var tcpClient = new TcpClient();
                    await tcpClient.ConnectAsync(peer.Ip, peer.Port);

                    await using var writer = new StreamWriter(tcpClient.GetStream());
                    await writer.WriteLineAsync(jsonMessage);
                    await writer.FlushAsync();
                }
                catch (Exception e) {
                    Extensions.WriteError($"Failed broadcasting {messageType.ToString()} to {peer.Ip}:{peer.Port}. Error: {e}");
                }
            }
        }

        public async Task BroadcastBlockAsync(Block block) {
            await BroadcastAsync(MessageType.Block, block);
        }

        public async Task BroadcastTransactionAsync(Transaction transaction) {
            await BroadcastAsync(MessageType.Transaction, transaction);
        }


        private async Task<NetworkMessage?> RequestAsync(string ip, int port, NetworkMessage requestMessage) {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(ip, port);

            var jsonRequest = JsonSerializer.Serialize(requestMessage);

            await using var writer = new StreamWriter(tcpClient.GetStream());
            await writer.WriteLineAsync(jsonRequest);
            await writer.FlushAsync();

            using var reader = new StreamReader(tcpClient.GetStream());
            var jsonResponse = await reader.ReadLineAsync();

            if (jsonResponse == null) return null;

            var responseMessage = JsonSerializer.Deserialize<NetworkMessage>(jsonResponse);
            Debug.Assert(responseMessage is not null);
            Debug.Assert(responseMessage.Data is not null);

            return responseMessage;
        }

        public async Task SyncChainAsync() {
            foreach (var peer in _connectedPeers) {
                try {
                    var responseMessage = await RequestAsync(peer.Ip, peer.Port, new NetworkMessage(MessageType.GetChain));

                    if (responseMessage != null) {
                        if (responseMessage.Type == MessageType.Chain) {
                            var receivedChain = responseMessage.Data.Value.Deserialize<List<Block>>();
                            Debug.Assert(receivedChain is not null);

                            lock (_chain) {
                                var isValid = _chain.TryReplaceChain(receivedChain);
                            }
                            Extensions.WriteSuccess($"Chain synchronized with peer {peer.Ip}:{peer.Port}");
                        }
                    }
                }
                catch (Exception e) {
                    Extensions.WriteError($"Failed synchronizing chain to {peer.Ip}:{peer.Port}. Error: {e}");
                }
            }
        }

        public async Task SyncMempoolAsync() {
            foreach (var peer in _connectedPeers) {
                try {
                    var responseMessage = await RequestAsync(peer.Ip, peer.Port, new NetworkMessage(MessageType.GetMempool));

                    if (responseMessage != null) {
                        if (responseMessage.Type == MessageType.Mempool) {
                            var receivedMempool = responseMessage.Data.Value.Deserialize<List<Mempool.PendingTransaction>>();
                            Debug.Assert(receivedMempool is not null);

                            lock (_chain) {
                                var isValid = _chain.Mempool.TryReplacePending(receivedMempool);
                            }
                            Extensions.WriteSuccess($"Mempool synchronized with peer {peer.Ip}:{peer.Port}");
                        }
                    }
                }
                catch (Exception e) {
                    Extensions.WriteError($"Failed synchronizing mempool to {peer.Ip}:{peer.Port}. Error: {e}");
                }
            }
        }

        public void AddNewPeers(List<Peer> peers) {
            _connectedPeers.AddRange(peers
                .Distinct()
                .Where(p => !IsSelfPeer(p) && ValidateNewPeer(p))
            );
        }
        private bool IsSelfPeer(Peer peer) {
            if (peer.Port != _port) return false;

            if (!IPAddress.TryParse(peer.Ip, out var address)) return false;
            if (IPAddress.IsLoopback(address)) return true; // 127.0.0.1 / ::1
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;

            var localAddresses = Dns.GetHostAddresses(Dns.GetHostName());
            return localAddresses.Any(local => local.Equals(address));
        }
        public async Task SyncPeersAsync() {
            var visited = new HashSet<Peer>();
            const int maxPeersToSync = 256;

            while (visited.Count < maxPeersToSync) {
                Peer? peer;
                List<Peer> peersSnapshot;
                lock (_connectedPeers) {
                    peer = _connectedPeers.FirstOrDefault(p => !visited.Contains(p));
                    if (peer is null) break;
                    visited.Add(peer);
                    peersSnapshot = new List<Peer>(_connectedPeers);
                }

                try {
                    var responseMessage = await RequestAsync(
                        peer.Ip,
                        peer.Port,
                        new NetworkMessage(MessageType.ExchangePeers, JsonSerializer.SerializeToElement(peersSnapshot))
                    );

                    if (responseMessage != null) {
                        if (responseMessage.Type == MessageType.Peers) {
                            var receivedPeers = responseMessage.Data.Value.Deserialize<List<Peer>>();
                            Debug.Assert(receivedPeers is not null);

                            lock (_connectedPeers) {
                                AddNewPeers(receivedPeers);
                            }
                            Extensions.WriteSuccess($"Peer-list synchronized with peer {peer.Ip}:{peer.Port}");
                        }
                    }
                }
                catch (Exception e) {
                    Extensions.WriteError($"Failed synchronizing peer-list to {peer.Ip}:{peer.Port}. Error: {e}");
                }
            }
        }



        public async Task ListenAsync() {
            _listener.Start();
            while (true) {
                var tcpClient = await _listener.AcceptTcpClientAsync();
                _ = HandleClientAsync(tcpClient); // task owns the client
            }
        }

        private async Task HandleClientAsync(TcpClient tcpClient) {
            using (tcpClient) {
                try {
                    var stream = tcpClient.GetStream();
                    using var reader = new StreamReader(stream);
                    var json = await reader.ReadLineAsync();
                    if (json is null) return;

                    var msg = JsonSerializer.Deserialize<NetworkMessage>(json);
                    if (msg is null) return;

                    await ProcessMessage(msg, stream);
                }
                catch (Exception e) {
                    Extensions.WriteError(e);
                }
            }
        }

        private async Task ProcessMessage(NetworkMessage message, NetworkStream networkStream) {
            switch (message.Type) {
                case MessageType.Block: {
                        if (!message.Data.HasValue) break;
                        var block = message.Data.Value.Deserialize<Block>();
                        if (block is null) break;

                        bool added;
                        lock (_chain) {
                            added = _chain.TryAddBlock(block);
                        }

                        if (added) {
                            Extensions.WriteSuccess($"Processed and added block with index #{block.Index}");
                            await BroadcastBlockAsync(block); // relay only blocks we hadn't seen
                        }
                        else {
                            // duplicate or invalid: never relay
                            Extensions.WriteError($"Rejected block #{block.Index}");
                        }
                    }
                    break;
                case MessageType.Transaction: {
                        if (!message.Data.HasValue) break;
                        var transaction = message.Data.Value.Deserialize<Transaction>();
                        if (transaction is null) break;

                        Failable<string> added;
                        lock (_chain) {
                            added = _chain.AddTransaction(transaction);
                        }

                        if (added.IsSuccess) {
                            Extensions.WriteSuccess($"Processed and added transaction with id #{transaction.Id}");
                            await BroadcastTransactionAsync(transaction);
                        }
                        else {
                            Extensions.WriteError($"Rejected transaction #{transaction.Id} : {added.Error}");
                        }
                        break;
                    }
                case MessageType.GetChain: {
                        NetworkMessage chainMessage;
                        lock (_chain) {
                            chainMessage = new NetworkMessage(MessageType.Chain, JsonSerializer.SerializeToElement(_chain.Chain));
                        }
                        await using var writer = new StreamWriter(networkStream);

                        await writer.WriteLineAsync(JsonSerializer.Serialize(chainMessage));
                        await writer.FlushAsync();
                    }
                    break;
                case MessageType.GetMempool: {
                        NetworkMessage mempoolMessage;
                        lock (_chain) {
                            mempoolMessage = new NetworkMessage(MessageType.Mempool, JsonSerializer.SerializeToElement(_chain.Mempool.RawPendingTransactions));
                        }
                        await using var writer = new StreamWriter(networkStream);

                        await writer.WriteLineAsync(JsonSerializer.Serialize(mempoolMessage));
                        await writer.FlushAsync();
                    }
                    break;
                case MessageType.ExchangePeers: {
                        if (!message.Data.HasValue) break;
                        var peers = message.Data.Value.Deserialize<List<Peer>>();
                        if (peers is null) break;

                        lock (_connectedPeers) {
                            AddNewPeers(peers);
                        }

                        NetworkMessage peersMessage;
                        lock (_connectedPeers) {
                            peersMessage = new NetworkMessage(MessageType.Peers, JsonSerializer.SerializeToElement(_connectedPeers));
                        }
                        await using var writer = new StreamWriter(networkStream);

                        await writer.WriteLineAsync(JsonSerializer.Serialize(peersMessage));
                        await writer.FlushAsync();
                    }
                    break;
                default:
                    throw new UnreachableException($"Unknown message type: {message.Type}");
            }
        }

        private bool ValidateNewPeer(Peer peer) {
            return !_connectedPeers.Exists(p => p.Ip == peer.Ip && p.Port == peer.Port);
        }
        public void AddPeer(Peer peer) {
            if (ValidateNewPeer(peer) && !IsSelfPeer(peer)) {
                _connectedPeers.Add(peer);
                Console.WriteLine($"New peer added: {peer.Ip}:{peer.Port}");
            }
        }
    }
}
