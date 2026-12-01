using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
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

        private Peer? _publicEndpoint;
        public Peer? PublicEndpoint => _publicEndpoint;

        private enum MessageType {
            Block,
            Transaction,


            GetMempool,
            Mempool,

            GetChain,
            Chain,

            ExchangePeers,
            Peers,

            GetBlock
        }
        private record NetworkMessage(MessageType Type, JsonElement? Data = null);

        public P2pService(BlockChain chain, int port) {
            this._chain = chain;
            _listener = new TcpListener(IPAddress.Any, port);
            _port = port;

            _publicEndpoint = DetectPublicIp() is { } ip
                ? new Peer(ip, port)
                : null;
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

        private async Task<Block?> RequestBlockAsync(string ip, int port, int index) {
            var responseMessage = await RequestAsync(
                ip,
                port,
                new NetworkMessage(MessageType.GetBlock, JsonSerializer.SerializeToElement(index)));

            if (responseMessage is null ||
                responseMessage.Type != MessageType.Block ||
                !responseMessage.Data.HasValue) {
                return null;
            }

            return responseMessage.Data.Value.Deserialize<Block>();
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
                                var isValid = _chain.Mempool.AddNewPending(receivedMempool);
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

        public async Task<int> RecoverMissingBlocksAsync(Peer peer) {
            var recovered = 0;

            while (true) {
                int nextIndex;
                lock (_chain) {
                    nextIndex = _chain.Chain[^1].Index + 1;
                }

                try {
                    var block = await RequestBlockAsync(peer.Ip, peer.Port, nextIndex);
                    if (block is null || block.Index != nextIndex) break;

                    bool added;
                    lock (_chain) {
                        added = _chain.TryAddBlock(block);
                    }

                    if (!added) break;

                    ++recovered;
                    Extensions.WriteSuccess($"Recovered missing block #{nextIndex} from {peer.Ip}:{peer.Port}");
                }
                catch (Exception e) {
                    Extensions.WriteError($"Failed recovering block #{nextIndex} from {peer.Ip}:{peer.Port}. Error: {e}");
                    break;
                }
            }

            return recovered;
        }

        private async Task RecoverMissingBlocksUpToAsync(int targetIndex) {
            while (true) {
                int nextIndex;
                lock (_chain) {
                    nextIndex = _chain.Chain[^1].Index + 1;
                }

                if (nextIndex >= targetIndex) return;

                List<Peer> peers;
                lock (_connectedPeers) {
                    peers = [.. _connectedPeers];
                }

                var recovered = false;
                foreach (var peer in peers) {
                    try {
                        var block = await RequestBlockAsync(peer.Ip, peer.Port, nextIndex);
                        if (block is null || block.Index != nextIndex) continue;

                        bool added;
                        lock (_chain) {
                            added = _chain.TryAddBlock(block);
                        }

                        if (!added) continue;

                        Extensions.WriteSuccess($"Recovered missing block #{nextIndex} from {peer.Ip}:{peer.Port}");
                        recovered = true;
                        break;
                    }
                    catch (Exception e) {
                        Extensions.WriteError($"Failed recovering block #{nextIndex} from {peer.Ip}:{peer.Port}. Error: {e}");
                    }
                }

                if (!recovered) return;
            }
        }

        private List<Peer> GetPeersForSharing() {
            var peers = new List<Peer>(_connectedPeers);
            var endpoint = _publicEndpoint;

            if (endpoint is not null && !peers.Any(p => SameEndpoint(p, endpoint))) {
                peers.Add(endpoint);
            }

            return peers;
        }

        private static bool SameEndpoint(Peer left, Peer right) {
            return left.Port == right.Port
                && IPAddress.TryParse(left.Ip, out var leftAddress)
                && IPAddress.TryParse(right.Ip, out var rightAddress)
                && leftAddress.Equals(rightAddress);
        }

        private bool IsSelfPeer(Peer peer) {
            if (_publicEndpoint is not null && SameEndpoint(peer, _publicEndpoint)) return true;
            if (peer.Port != _port) return false;

            if (!IPAddress.TryParse(peer.Ip, out var address)) return false;
            if (IPAddress.IsLoopback(address)) return true; // 127.0.0.1 / ::1
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;

            var localAddresses = Dns.GetHostAddresses(Dns.GetHostName());
            return localAddresses.Any(local => local.Equals(address));
        }

        private static string? DetectPublicIp() {
            var candidates = new List<(IPAddress Address, bool Private, int Priority)>();
            var seen = new HashSet<string>();

            void Add(IPAddress address, int priority) {
                if (!IsUsableIPv4(address)) return;
                if (!seen.Add(address.ToString())) return;

                candidates.Add((address, IsPrivateIPv4(address), priority));
            }

            try {
                foreach (var address in Dns.GetHostAddresses(Dns.GetHostName())) {
                    Add(address, 4);
                }
            }
            catch (SocketException) {
                // No DNS/host addresses available
            }

            try {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    var typePriority = nic.NetworkInterfaceType switch {
                        NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 => 0,
                        _ => 1
                    };

                    // Adapters with a default gateway are more likely to be the real uplink
                    var priority = nic.GetIPProperties().GatewayAddresses.Count > 0
                        ? typePriority
                        : typePriority + 2;

                    foreach (var unicast in nic.GetIPProperties().UnicastAddresses) {
                        Add(unicast.Address, priority);
                    }
                }
            }
            catch (NetworkInformationException) {
                // Keep whatever Dns.GetHostAddresses returned
            }
            catch (PlatformNotSupportedException) {
                // Keep whatever Dns.GetHostAddresses returned
            }

            return candidates
                .OrderBy(candidate => candidate.Private)
                .ThenBy(candidate => candidate.Priority)
                .Select(candidate => candidate.Address.ToString())
                .FirstOrDefault();
        }

        private static bool IsUsableIPv4(IPAddress address) {
            if (address.AddressFamily != AddressFamily.InterNetwork) return false;
            if (IPAddress.IsLoopback(address)) return false;

            var bytes = address.GetAddressBytes();
            if (bytes[0] == 0) return false;                                    // "this" network
            if (bytes[0] == 169 && bytes[1] == 254) return false;               // link-local / APIPA
            if (bytes[0] >= 224) return false;                                  // multicast and reserved

            return true;
        }

        private static bool IsPrivateIPv4(IPAddress address) {
            var bytes = address.GetAddressBytes();

            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127); // carrier-grade NAT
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
                    peersSnapshot = GetPeersForSharing();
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

                        int lastIndex;
                        lock (_chain) {
                            lastIndex = _chain.Chain[^1].Index;
                        }

                        if (block.Index > lastIndex + 1) {
                            Extensions.WriteError($"Detected missing blocks {lastIndex + 1}..{block.Index - 1}, recovering by index");
                            await RecoverMissingBlocksUpToAsync(block.Index);
                        }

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
                case MessageType.GetBlock: {
                        if (!message.Data.HasValue) break;
                        var index = message.Data.Value.Deserialize<int>();

                        Block? block;
                        lock (_chain) {
                            block = _chain.GetBlockByIndex(index);
                        }

                        if (block is null) break;

                        var blockMessage = new NetworkMessage(MessageType.Block, JsonSerializer.SerializeToElement(block));
                        await using var writer = new StreamWriter(networkStream);

                        await writer.WriteLineAsync(JsonSerializer.Serialize(blockMessage));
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
                            peersMessage = new NetworkMessage(MessageType.Peers, JsonSerializer.SerializeToElement(GetPeersForSharing()));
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

        public bool AssignPublicPeer(Peer peer) {
            if (!IPAddress.TryParse(peer.Ip, out var address)) {
                Extensions.WriteError($"Error: Could not parse the ip address \"{peer.Ip}\"");
                return false;
            }

            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) {
                Extensions.WriteError("Error: the advertised endpoint cannot use a wildcard address");
                return false;
            }

            if (peer.Port is < 1 or > 65535) {
                Extensions.WriteError($"Error: {peer.Port} is not a valid port");
                return false;
            }

            var endpoint = new Peer(address.ToString(), peer.Port);

            lock (_connectedPeers) {
                _publicEndpoint = endpoint;
                _connectedPeers.RemoveAll(existing => SameEndpoint(existing, endpoint));
            }

            return true;
        }
    }
}
