using System.Runtime.CompilerServices;

namespace First {
    public sealed record CorruptedTransactionInfo(int Index, string TransactionId, string OriginalHash, string CurrentHash);

    public class Block : ICloneable {
        public int Index { get; set; }
        public DateTime TimeStamp { get; set; }
        public required List<Transaction> Transactions { get; set; }
        public string PreviousHash { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public UInt64 Nonce { get; set; }
        public string MerkleRoot { get; set; } = string.Empty;
        public double MiningDuration { get; set; }
        public int DifficultyAtMining { get; set; }
        public List<string> ReferenceTransactionHashes { get; set; } = [];


        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Block Clone() {
            return new Block {
                Index = Index,
                TimeStamp = TimeStamp,
                Transactions = Transactions,
                PreviousHash = PreviousHash,
                Hash = Hash,
                Nonce = Nonce,
                MerkleRoot = MerkleRoot,
                MiningDuration = MiningDuration,
                DifficultyAtMining = DifficultyAtMining,
                ReferenceTransactionHashes = [.. ReferenceTransactionHashes]
            };
        }

        object ICloneable.Clone() => Clone();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool DataEquals(Block? other) {
            if (other is null) return false;
            if (Index != other.Index) return false;
            if (TimeStamp != other.TimeStamp) return false;
            if (!Transactions.SequenceEqual(other.Transactions)) return false;
            if (PreviousHash != other.PreviousHash) return false;
            if (DifficultyAtMining != other.DifficultyAtMining) return false;
            if (MerkleRoot != other.MerkleRoot) return false;

            return true;
        }

        public void CaptureReferenceTransactionHashes() {
            ReferenceTransactionHashes = Transactions
                .Select(BlockHashing.ComputeTransactionHash)
                .ToList();
        }

        public List<CorruptedTransactionInfo> FindCorruptedTransactions() {
            var corrupted = new List<CorruptedTransactionInfo>();
            int count = Math.Max(Transactions.Count, ReferenceTransactionHashes.Count);

            for (int i = 0; i < count; i++) {
                var hasTransaction = i < Transactions.Count;
                var hasReference = i < ReferenceTransactionHashes.Count;

                var currentHash = hasTransaction
                    ? BlockHashing.ComputeTransactionHash(Transactions[i])
                    : "<missing>";
                var originalHash = hasReference
                    ? ReferenceTransactionHashes[i]
                    : "<missing>";

                if (!string.Equals(currentHash, originalHash, StringComparison.Ordinal)) {
                    var transactionId = hasTransaction ? Transactions[i].Id : "<missing>";
                    corrupted.Add(new CorruptedTransactionInfo(i, transactionId, originalHash, currentHash));
                }
            }

            return corrupted;
        }
    }
}
