using System.Diagnostics;
using static First.TransactionService;

namespace First {
    public enum BlockValidationError {
        Hash,
        PreviousHash,
        DifficultyAtMining,
        MerkleRoot,
        NonEmptyGenesisBlock,
        InvalidTransactions // block contains invalid transactions (e.g., invalid coinbase amount)
    }


    public class BlockChain {
        public int Difficulty { get; private set; }
        public List<Block> Chain { get; set; }
        private readonly HashingService _hashingService;
        private readonly BalanceService _balanceService;
        private readonly MiningService _miningService;
        private readonly TransactionService _transactionService;
        public Mempool Mempool { get; private set; }
        public int MaxTransactionsPerBock { get; private set; } = 3;

        public readonly double _targetBlockTime = 3;
        public readonly int _adjustmentInterval = 2;
        private readonly decimal _initialMinerReward = 50;
        private readonly uint _halvingInterval = 5; // half every 5 blocks

        public BlockChain(int difficulty = 4, bool singleThreaded = false, bool useGpu = true) {
            Difficulty = difficulty;
            Chain = new List<Block>();
            Mempool = new Mempool(this);
            _hashingService = new HashingService();
            _miningService = new MiningService(singleThreaded, useGpu);
            _balanceService = new BalanceService();
            _transactionService = new TransactionService();
            AddGenesisBlock();
        }


        private decimal GetRewardForBlock(int blockIndex) {
            var halvings = (int)(blockIndex / _halvingInterval);
            return _initialMinerReward / (decimal)Math.Pow(2, halvings);
        }

        private void AddGenesisBlock() {
            Debug.Assert(Chain.Count == 0, "Non empty chain");

            var genesisBlock = new Block {
                Index = 0,
                TimeStamp = new DateTime(0),
                Transactions = [],
                PreviousHash = "0",
                Nonce = 24640,
                Hash = "09ee8521fd8184d93e2fc3157f65a634b75538a939ecaf6c9a6d8a976cdc8494"
            };

            genesisBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(genesisBlock.Transactions);
            genesisBlock.CaptureReferenceTransactionHashes();
            Chain.Add(genesisBlock);
        }

        private bool DuplicateTransactionId(Transaction transaction) {
            foreach (var block in Chain) { // WARNING: Use a parallel loop if needed in the future
                foreach (var t in block.Transactions) {
                    if (t.Id == transaction.Id) {
                        return true;
                    }
                }
            }
            return false;
        }

        public bool IsAlreadyInChain(string txId) {
            foreach (var block in Chain) {
                foreach (var t in block.Transactions) {
                    if (t.Id == txId) return true;
                }
            }
            return false;
        }

        private bool TransactionOrItsIdExists(Transaction transaction, int transactionLocalIndex, List<Transaction> localTransactions) {
            if (DuplicateTransactionId(transaction)) return true;

            foreach (var (i, t) in localTransactions.Index()) {
                if (transactionLocalIndex == i) continue;

                if (t.Id == transaction.Id) {
                    return true;
                }
            }
            return false;
        }

        public Failable<string> AddTransaction(Transaction transaction) {
            if (transaction.IsCoinbase || transaction.From == "Coinbase") {
                return Result.Failure("Invalid Coinbase usage");
            }

            if (DuplicateTransactionId(transaction)) {
                return TransactionValidationError.DuplicateId.ToString();
            }

            if (!_balanceService.HasSufficientBalance(transaction.From, transaction.Amount, Chain, Mempool.PendingTransactions.ToList())) {
                var msg = $"Insufficient balance for transaction {transaction}";
                Extensions.WriteError(msg);
                return Result.Failure(msg);
            }

            if (!Mempool.AddTransaction(transaction).Verify(out var reason)) {
                return reason.ToString();
            }

            return Result.Success();
        }

        public Failable<(int index, string reason)> AddTransactions(IEnumerable<Transaction> transactions) {
            foreach (var (i, t) in transactions.Index()) {
                if (!AddTransaction(t).Verify(out var reason)) {
                    return (i, reason);
                }
            }
            return Result.Success();
        }

        public Result<Block, (int transactionIndex, TransactionValidationError reason)> MinePending(string minerAddress) {
            var batch = Mempool.Peek(MaxTransactionsPerBock - 1);

            foreach (var (index, transaction) in batch.Index()) {
                var valid = _transactionService.ValidateTransaction(transaction);

                if (valid.IsFailure) {
                    Extensions.WriteError($"Invalid transaction: {valid.Error}");
                    return (index, valid.Error);
                }

                if (_balanceService.HasSufficientBalance(transaction.From, transaction.Amount, Chain, batch.Where(t => t != transaction).ToList()) == false) {
                    Extensions.WriteError($"Insufficient balance for transaction: \"{transaction}\"");
                    return (index, TransactionValidationError.InsufficientBalance);
                }

                if (TransactionOrItsIdExists(transaction, index, batch)) { // TODO: Combine verifications for all transactions in the block into a single loop
                    Extensions.WriteError($"Transaction with the same id already exists: \"{transaction.Id}\"");
                    return (index, TransactionValidationError.DuplicateId);
                }
            }

            var coinbaseTransaction = Transaction.CreateCoinbaseTransaction(minerAddress, GetRewardForBlock(Chain.Count));
            batch.Insert(0, coinbaseTransaction);

            var lastBlock = Chain[Chain.Count - 1];

            var newBlock = new Block {
                Index = lastBlock.Index + 1,
                TimeStamp = DateTime.UtcNow,
                Transactions = batch,
                PreviousHash = lastBlock.Hash
            };

            if (!ValidateBlockTransactions(newBlock, Chain)) {
                return (-1, TransactionValidationError.Unknown);
            }

            newBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(newBlock.Transactions);
            newBlock.CaptureReferenceTransactionHashes();
            _miningService.MineBlock(newBlock, Difficulty);
            Chain.Add(newBlock);
            Mempool.RemoveTransactions(batch);

            if (newBlock.Index % _adjustmentInterval == 0) {
                AdjustDifficulty();
            }

            return newBlock;
        }

        public Result<MerkleProof, string> GetMerkleProof(string transactionId) {
            foreach (var block in Chain) {
                var proof = _hashingService.GetMerkleProof(block.Transactions, transactionId);
                if (proof is not null) {
                    return Result.Success(proof);
                }
            }

            return Result.Failure($"Transaction '{transactionId}' was not found in the chain.");
        }

        public bool VerifyMerkleProof(Transaction transaction, MerkleProof proof) {
            return _hashingService.VerifyMerkleProof(transaction, proof);
        }

        public bool VerifyMerkleProof(Transaction transaction, MerkleProof proof, string expectedMerkleRoot) {
            return _hashingService.VerifyMerkleProof(transaction, proof, expectedMerkleRoot);
        }

        public Block? GetBlockByIndex(int index) { // FIXME: Why int32?
            if (index < 0 || index >= Chain.Count) {
                return null;
            }
            return Chain[index];
        }

        // public Block? FindBlockByData(string data) {
        //     return Chain.Find(b => b.Data.Contains(data, StringComparison.OrdinalIgnoreCase));
        // }

        public bool IsChainValid(List<Block>? chain = null) {
            chain ??= Chain;
            return FindFirstInvalidBlock(chain).IsSuccess;
        }

        public Failable<(int blockIndex, BlockValidationError reason)> FindFirstInvalidBlock(List<Block>? chain = null) {
            chain ??= Chain;
            for (int i = 1; i < chain.Count; ++i) {
                var currentBlock = chain[i];
                var previousBlock = chain[i - 1];

                if (currentBlock.Hash != _hashingService.ComputeHash(currentBlock)) {
                    return (i, BlockValidationError.Hash);
                }

                if (currentBlock.PreviousHash != previousBlock.Hash) {
                    return (i, BlockValidationError.PreviousHash);
                }

                if (!currentBlock.Hash.StartsWith(new string('0', currentBlock.DifficultyAtMining))) {
                    return (i, BlockValidationError.DifficultyAtMining);
                }

                var computedMerkleRoot = _hashingService.ComputeMerkleRoot(currentBlock.Transactions);
                if (currentBlock.MerkleRoot != computedMerkleRoot) {
                    return (i, BlockValidationError.MerkleRoot);
                }

                if (i == 0) {
                    if (currentBlock.Transactions.Count != 0 || currentBlock.DifficultyAtMining != 1) {
                        return (i, BlockValidationError.NonEmptyGenesisBlock);
                    }
                }

                if (!ValidateBlockTransactions(currentBlock, chain.Take(i).ToList())) {
                    return (i, BlockValidationError.InvalidTransactions);
                }
            }
            return Result.Success();
        }

        public int RepairChain(int startIndex) {
            // Debug.Assert(IsChainValid() == false);
            int reMinedBlocks = 0;
            // Start from startIndex to also handle the block at startIndex if it has invalid transactions
            for (int i = startIndex; i < Chain.Count; ++i) {
                var currentBlock = Chain[i];
                var previousBlock = i > startIndex ? Chain[i - 1] : null;


                if (previousBlock != null && (previousBlock.Hash != _hashingService.ComputeHash(previousBlock) || !previousBlock.Hash.StartsWith(new string('0', previousBlock.DifficultyAtMining)))) {
                    previousBlock.Nonce = 0;
                    _miningService.MineBlock(previousBlock, previousBlock.DifficultyAtMining);
                    ++reMinedBlocks;
                }


                if (currentBlock.PreviousHash != (previousBlock?.Hash ?? currentBlock.PreviousHash)) {
                    currentBlock.PreviousHash = previousBlock?.Hash ?? currentBlock.PreviousHash;
                    currentBlock.Nonce = 0;
                    _miningService.MineBlock(currentBlock, currentBlock.DifficultyAtMining);
                    ++reMinedBlocks;
                }

                if (!ValidateBlockTransactions(currentBlock, Chain.Take(i).ToList())) {
                    var existingCoinbase = currentBlock.Transactions[0];
                    var coinbaseTo = existingCoinbase.To;
                    // Replace the coinbase transaction with a valid one (correct reward amount)
                    var validCoinbase = Transaction.CreateCoinbaseTransaction(coinbaseTo, GetRewardForBlock(currentBlock.Index));
                    currentBlock.Transactions[0] = validCoinbase;
                    currentBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(currentBlock.Transactions);
                    currentBlock.Nonce = 0;
                    _miningService.MineBlock(currentBlock, currentBlock.DifficultyAtMining);
                    ++reMinedBlocks;
                }
            }
            return reMinedBlocks;
        }

        private void AdjustDifficulty() {
            var recent = Chain.Where(b => b.Index > 0).TakeLast(_adjustmentInterval).ToList();
            if (recent.Count == 0) return;

            var avgTime = recent.Average(b => b.MiningDuration);

            if (avgTime < _targetBlockTime) {
                ++Difficulty;
                Console.WriteLine($"Difficulty increased to {Difficulty}");
            }
            else if (avgTime > _targetBlockTime) {
                Difficulty = Math.Max(1, Difficulty - 1);
                Console.WriteLine($"Difficulty decreased to {Difficulty}");
            }
        }

        public bool TryAddBlock(Block block) {
            var lastBlock = Chain.LastOrDefault()!; // genesis block is always present

            if (lastBlock.Index + 1 != block.Index) return false;
            if (block.PreviousHash != lastBlock.Hash) return false;

            if (ValidateBlockTransactions(block, Chain)) {
                Chain.Add(block);
                Mempool.RemoveTransactions(block.Transactions);
                return true;
            }
            return false;
        }

        public bool ValidateBlockTransactions(Block block, List<Block> chainHistory) {
            if (block.Transactions == null || block.Transactions.Count > MaxTransactionsPerBock/* || block.Transactions.Count == 0*/) {
                return false;
            }

            var rewardTransaction = block.Transactions.FirstOrDefault();
            if (rewardTransaction is null ||
                !rewardTransaction.IsCoinbase ||
                rewardTransaction.Amount != GetRewardForBlock(block.Index) ||
                string.IsNullOrWhiteSpace(rewardTransaction.To)) {

                return false;
            }

            var ids = chainHistory
                .SelectMany(b => b.Transactions)
                .Select(t => t.Id)
                .ToHashSet();
            var accepted = new List<Transaction>();

            foreach (var transaction in block.Transactions.Skip(1)) {
                if (transaction.IsCoinbase) return false;

                if (ids.Contains(transaction.Id))
                    return false;

                var validateResult = _transactionService.ValidateTransaction(transaction);
                if (validateResult.IsFailure) {
                    return false;
                }

                if (!_balanceService.HasSufficientBalance(transaction.From, transaction.Amount, chainHistory, accepted)) {
                    return false;
                }

                accepted.Add(transaction);
            }

            return true;
        }

        public bool TryReplaceChain(List<Block> newChain) {
            if (newChain.Count <= Chain.Count) {
                return false;
            }
            if (!IsChainValid(newChain)) {
                return false;
            }
            if (newChain.Sum(x => x.DifficultyAtMining) < Chain.Sum(x => x.DifficultyAtMining)) {
                return false;
            }

            Chain = new(newChain);
            RevalidateMempool();
            return true;
        }

        public void RevalidateMempool() {
            var pending = Mempool.PendingTransactions.ToList();
            Mempool.RemoveTransactions(pending);

            foreach (var transaction in pending) {
                _ = AddTransaction(transaction);
            }
        }
    }
}
