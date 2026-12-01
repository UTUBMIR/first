using System.Text.Json;

namespace First {
    public sealed record BlockChainSaveData(List<Block> Chain, List<Peer> Peers, Peer? PublicEndpoint = null);

    public class BlockChainSavingService {
        private static readonly JsonSerializerOptions JsonOptions = new() {
            WriteIndented = true
        };

        private readonly string _saveDirectory;
        private readonly string _saveFilePath;

        public BlockChainSavingService(string? saveDirectory = null) {
            _saveDirectory = saveDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FirstBlockchain");
            _saveFilePath = Path.Combine(_saveDirectory, "blockchain-state.json");
        }

        public string SaveFilePath => _saveFilePath;

        public void Save(BlockChain chain, P2pService p2pService) {
            Directory.CreateDirectory(_saveDirectory);

            var data = new BlockChainSaveData(
                [.. chain.Chain],
                [.. p2pService.ConnectedPeers],
                p2pService.PublicEndpoint);

            var json = JsonSerializer.Serialize(data, JsonOptions);
            File.WriteAllText(_saveFilePath, json);
        }

        public bool TryLoad(BlockChain chain, P2pService p2pService, out string error) {
            if (!File.Exists(_saveFilePath)) {
                error = $"Save file not found: {_saveFilePath}";
                return false;
            }

            try {
                var json = File.ReadAllText(_saveFilePath);
                var data = JsonSerializer.Deserialize<BlockChainSaveData>(json, JsonOptions);
                if (data is null) {
                    error = "Save file is empty or invalid.";
                    return false;
                }

                if (data.Chain.Count == 0) {
                    error = "Saved chain is empty.";
                    return false;
                }

                if (!chain.IsChainValid(data.Chain)) {
                    error = "Saved chain is invalid.";
                    return false;
                }

                chain.Chain = new List<Block>(data.Chain);
                chain.Mempool.RemoveTransactions(chain.Mempool.PendingTransactions.ToList());

                if (data.PublicEndpoint is not null) {
                    p2pService.AssignPublicPeer(data.PublicEndpoint);
                }

                foreach (var peer in data.Peers) {
                    p2pService.AddPeer(peer);
                }

                error = string.Empty;
                return true;
            }
            catch (Exception ex) {
                error = ex.Message;
                return false;
            }
        }
    }
}
