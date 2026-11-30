using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ILGPU.IR.Transformations;

namespace First {
    public class P2pService {
        private readonly BlockChain _chain;
        private readonly TcpListener _listener;

        private readonly List<(string ip, int port)> _connectedPeers = new();

        private enum MessageType {
            Block
        }
        private record NetworkMessage(MessageType Type, JsonElement Data);

        public P2pService(BlockChain chain, int port) {
            this._chain = chain;
            _listener = new TcpListener(IPAddress.Any, port);
        }

        public async Task BroadcastBlockAsync(Block block) {
            var message = new NetworkMessage(
                MessageType.Block,
                JsonSerializer.SerializeToElement(block)
            );

            var jsonMessage = JsonSerializer.Serialize(message);

            foreach (var peer in _connectedPeers) {
                try {
                    using var tcpClient = new TcpClient();
                    await tcpClient.ConnectAsync(peer.ip, peer.port);

                    using var writer = new StreamWriter(tcpClient.GetStream());
                    await writer.WriteLineAsync(jsonMessage);
                    await writer.FlushAsync();
                }
                catch (Exception e) {
                    Extensions.WriteError($"Failed broadcasting block to {peer.ip}:{peer.port}. Error: {e}");
                    throw;
                }
            }
        }

        public async Task ListenAsync() {
            _listener.Start();
            while (true) {
                using var tcpClient = await _listener.AcceptTcpClientAsync();

                try {
                    using var reader = new StreamReader(tcpClient.GetStream());
                    var jsonMessage = await reader.ReadLineAsync();
                    if (jsonMessage is null) continue;

                    ProcessMessage(JsonSerializer.Deserialize<NetworkMessage>(jsonMessage));
                }
                catch (Exception e) {
                    Extensions.WriteError(e);
                    throw;
                }
            }
        }

        private void ProcessMessage(NetworkMessage message) {
            switch (message.Type) {
                case MessageType.Block:
                    var block = JsonSerializer.Deserialize<Block>(message.Data);
                    if (block is null) break;
                    if (_chain.TryAddBlock(block)) {
                        Extensions.WriteSuccess($"Processed and added block with index #{block.Index}");
                    }
                    else {
                        Extensions.WriteError($"Failed to add block with index #{block.Index}");
                    }
                    break;
                default:
                    throw new UnreachableException($"Unknown message type: {message.Type}");
            }
        }

        public void AddPeer(string ip, int port) {
            if (!_connectedPeers.Exists(p => p.ip == ip && p.port == port)) {
                _connectedPeers.Add((ip, port));
                Console.WriteLine($"New peer added: {ip}:{port}");
            }
        }
    }
}
