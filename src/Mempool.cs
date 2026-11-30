namespace First {
    public class Mempool {
        public enum ValidationError {
            InvalidTransaction,
            DuplicateTransaction,
            TooManyOutgoing,
            ExpiredTransaction,
        }
        private readonly List<PendingTransaction> _pending = new List<PendingTransaction>();

        private readonly TransactionService _transactionService = new TransactionService();
        private readonly BlockChain _blockChain;

        public int Count => _pending.Count;

        public IReadOnlyList<PendingTransaction> RawPendingTransactions => _pending.AsReadOnly();
        public IReadOnlyList<Transaction> PendingTransactions => _pending.ConvertAll(t => t.Transaction).AsReadOnly();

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

            var now = DateTime.UtcNow;
            _pending.RemoveAll(t => (now - t.TimeAdded).TotalMinutes > 2);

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
            return _pending.Take(maxCount).Select(t => t.Transaction).ToList();
        }

        public void RemoveTransactions(List<Transaction> transactions) {
            var ids = transactions.Select(t => t.Id).ToHashSet();
            _pending.RemoveAll(t => ids.Contains(t.Transaction.Id));
        }

        public bool TryReplacePending(List<PendingTransaction> newPending) {
            if (newPending.Count <= _pending.Count) {
                return false;
            }

            _pending.Clear();
            _pending.AddRange(newPending);
            return true;
        }

    }
}
