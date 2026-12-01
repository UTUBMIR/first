namespace First {
    public class Mempool {
        public enum ValidationError {
            InvalidTransaction,
            DuplicateTransaction,
            TooManyOutgoing,
            ExpiredTransaction,
        }
        private readonly List<PendingTransaction> _pending = new List<PendingTransaction>();

        private static readonly TimeSpan PendingTransactionLifetime = TimeSpan.FromMinutes(2);

        private readonly TransactionService _transactionService = new TransactionService();
        private readonly BlockChain _blockChain;

        public int Count => _pending.Count(t => !IsExpired(t));

        public IReadOnlyList<PendingTransaction> RawPendingTransactions =>
            _pending.Where(t => !IsExpired(t)).ToList().AsReadOnly();
        public IReadOnlyList<Transaction> PendingTransactions =>
            _pending.Where(t => !IsExpired(t)).Select(t => t.Transaction).ToList().AsReadOnly();

        public int MaxOutcomingPerWallet { get; private set; } = 3;

        public class PendingTransaction {
            public Transaction Transaction { get; }
            public DateTime TimeAdded { get; }


            public PendingTransaction(Transaction transaction) {
                Transaction = transaction;
                TimeAdded = DateTime.UtcNow;
            }
        }

        public Mempool(BlockChain blockChain) {
            _blockChain = blockChain;
        }

        public Failable<ValidationError> AddTransaction(Transaction transaction) {
            RemoveExpired();

            if (_transactionService.ValidateTransaction(transaction).IsFailure) {
                return ValidationError.InvalidTransaction;
            }

            if (_blockChain.IsAlreadyInChain(transaction.Id)) {
                return ValidationError.DuplicateTransaction;
            }

            if (_pending.Any(t => t.Transaction.Id == transaction.Id)) {
                return ValidationError.DuplicateTransaction;
            }

            var outgoingCount = _pending.Count(t =>
                t.Transaction.From == transaction.From &&
                t.Transaction.Id != transaction.Id);
            if (outgoingCount >= MaxOutcomingPerWallet) {
                return ValidationError.TooManyOutgoing;
            }

            _pending.Add(new PendingTransaction(transaction));
            return Result.Success();
        }

        public Failable<(int index, ValidationError reason)> AddTransactions(IEnumerable<Transaction> transactions) {
            foreach (var (i, t) in transactions.Index()) {
                if (!AddTransaction(t).Verify(out var reason)) {
                    return (i, reason);
                }
            }
            return Result.Success();
        }

        public List<Transaction> Peek(int maxCount) {
            RemoveExpired();
            return _pending.Take(maxCount).Select(t => t.Transaction).ToList();
        }

        private static bool IsExpired(PendingTransaction pendingTransaction) {
            return DateTime.UtcNow - pendingTransaction.TimeAdded > PendingTransactionLifetime;
        }

        private void RemoveExpired() {
            _pending.RemoveAll(IsExpired);
        }

        public void RemoveTransactions(List<Transaction> transactions) {
            var ids = transactions.Select(t => t.Id).ToHashSet();
            _pending.RemoveAll(t => ids.Contains(t.Transaction.Id));
        }

        public bool AddNewPending(List<PendingTransaction> newPending) {
            foreach (var t in newPending) {
                _ = AddTransaction(t.Transaction);
            }

            return true;
        }

    }
}
