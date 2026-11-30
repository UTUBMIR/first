namespace First {
    public class WalletManager {
        private readonly WalletService _walletService;
        public enum WalletCreateError {
            DuplicateWalletName
        }

        public List<Wallet> Wallets { get; set; }

        public WalletManager(WalletService walletService) {
            _walletService = walletService;
            Wallets = [];
            SeedDefaultWallets();
        }

        public Result<Wallet, WalletCreateError> CreateWallet(string name) {
            if (Wallets.Any(w => w.Name == name)) {
                return WalletCreateError.DuplicateWalletName;
            }

            var wallet = _walletService.CreateWallet(name);
            Wallets.Add(wallet);

            return wallet;
        }

        private void SeedDefaultWallets() {
            (string Name, string PrivateKeyBase64)[] defaultWallets = [
                ("Alice", "MIHcAgEBBEIBPKuhnQZ0GjQk7bv6oylpCmYgTaWt4pWXyQk0ywGDoGBvl5Qum6qRCrZJnXr25sE+0LY2kdL4rar7qQW3A1wxiRKgBwYFK4EEACOhgYkDgYYABAC2LoHVdusgF1ETnUmfjFXnuGt4YrWpD77nMrk5/nWzhBDKGOQC+3vTcGjHWkYOnT5u3XZQ8db87XFYBudxwYh+pwGHUm27XJOgJxjI4f8pHyY6fnx3Fc5ophH0uWi2hRm6cInb0/QU+XiEEYEScwrxI6a64NN2Qt0HNwHEP05lV7GDnA=="),
                ("Bob",   "MIHcAgEBBEIBwQzEePh5N2OA6vSqWJTeILp+vOLi+xKydSd5ECBP0ZCUH1C0NOdVoss21qs6EZ+thTn59xsATQOsOn+VylVd+5SgBwYFK4EEACOhgYkDgYYABABp5aUJ6g3m8XAmUMRpc6OKjWgmoF7ZUKzfDHpKLa+gQYJNc1rYzbcw8kTvmt4g4u0dwap15/+mcNzBNlr78GpbUQGiYjbvpLASsIZtnu4N1dF+WMgR2suBzj44Ufi1NQ8XugGeyxSOUT551nvUc4m5Y38Em1Wd/o2YF+WbFM7Fx8ZbKg=="),
                ("Illya", "MIHcAgEBBEIBdNjmaKkx0xe6lnxNP2FX/6PGxP0P4Tt3NncVQqvoNPKq4FIoSK9t4MOZZdpc4AvEF3nIyP07KNua5d3kzJIQIa+gBwYFK4EEACOhgYkDgYYABACzm24CmU7RgkQMcuI7kSPT/lbJrW5FetFKq735kgqA9W3Q8QKuRQ62YOp6oFR5U067Ej6unSGElMIU4Yz1fnq5iQAti9yhe69iZHFVahLvkFO/02qQm3MCPskBlN3YDqABr7Ew+37sWF5LRxz+YBubqEsOb/z22HBpk/V9x9bGWoFqSg=="),
                ("Tom",   "MIHcAgEBBEIAEs9jT13uXI5SUnFrNstgIJ3Z14JdWVgD92GOr2SbNysQH4Int+nzqfVkSs1sT5NAyAnZ6k4Fq0IZsBumBecpiH6gBwYFK4EEACOhgYkDgYYABAGeOC/bkiAiwQpbjoVD7SwLrs2ccMLgbVWDqTSFwJYHjZAizGp3B+0gWa3WyUlUJqWmqPMswiVIc83s8LWZASeFXgDLrdy3egtWl7tu+6vUHT1ucDrSpuYQcbp9rPKQSTwkszS+AwYmrXQltEBBVTK+MIM6I1GCr+JQCKWhn0RBXlUt9w==")
            ];

            foreach (var (name, privateKeyBase64) in defaultWallets) {
                var wallet = _walletService.ImportWallet(name, Convert.FromBase64String(privateKeyBase64));
                Wallets.Add(wallet);
            }
        }
    }
}
