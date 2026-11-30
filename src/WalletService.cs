using System.Security.Cryptography;

namespace First {
    public class WalletService {
        public Wallet CreateWallet(string name) {
            using var ecdsa = ECDsa.Create();
            var privateKey = ecdsa.ExportECPrivateKey();
            var publicKey = ecdsa.ExportSubjectPublicKeyInfo();
            var address = GetAddress(publicKey);

            return new Wallet(name, address, publicKey, privateKey);
        }

        public Wallet ImportWallet(string name, byte[] privateKey) {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportECPrivateKey(privateKey, out _);
            var publicKey = ecdsa.ExportSubjectPublicKeyInfo();
            var address = GetAddress(publicKey);

            return new Wallet(name, address, publicKey, privateKey);
        }

        public bool VerifySignature(byte[] data, byte[] signature, byte[] publicKey) {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);

            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }

        public string GetAddress(byte[] publicKey) {
            return Convert.ToBase64String(publicKey)[^10..];
        }
    }
}
