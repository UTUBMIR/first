namespace First {
    public class BalanceService {
        public decimal GetBalance(string address, List<Block> chain) {
            decimal balance = 0;

            foreach (var block in chain) {
                foreach (var transaction in block.Transactions) {
                    if (transaction.To == address) {
                        balance += transaction.Amount;
                    }

                    if (transaction.From == address) {
                        balance -= transaction.Amount;
                    }
                }
            }

            return balance;
        }

        public decimal GetPendingIncoming(string address, IEnumerable<Transaction> pendingTransactions) {
            return pendingTransactions
                .Where(t => t.To == address)
                .Sum(t => t.Amount);
        }

        public decimal GetPendingOutgoing(string address, IEnumerable<Transaction> pendingTransactions) {
            return pendingTransactions
                .Where(t => t.From == address)
                .Sum(t => t.Amount);
        }

        // Spendable balance: confirmed funds minus what is already reserved by pending outgoing transactions
        public decimal GetAvailableBalance(string address, List<Block> chain, IEnumerable<Transaction> pendingTransactions) {
            return GetBalance(address, chain) - GetPendingOutgoing(address, pendingTransactions);
        }

        public bool HasSufficientBalance(string address, decimal amount, List<Block> chain, List<Transaction> transactions) {
            var balance = GetBalance(address, chain);

            foreach (var transaction in transactions) {
                if (transaction.From == address) {
                    balance -= transaction.Amount;
                }
            }

            return balance >= amount;
        }
    }
}
