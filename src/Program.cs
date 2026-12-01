using System.Net;
using First;


const string portError = "Error: number {0} is outside the valid port range (1, 65535)";

var port = Extensions.GetNumber("Enter your own port: ", portError, [1, 65535]);

var blockChain = new BlockChain(4);
var displayService = new BlockChainDisplayService();
var transactionService = new TransactionService();
var walletService = new WalletService();
var walletManager = new WalletManager(walletService);
var p2pService = new P2pService(blockChain, port);
var savingService = new BlockChainSavingService();

Peer GetPeer(Peer? defaultPeer = null, string? header = null) {
    Console.Clear();
    Console.Write("\x1b[3J");

    if (header is not null) {
        Console.WriteLine(header);
        Console.WriteLine();
    }

    string ip;
    while (true) {
        var suggestion = defaultPeer is null ? "" : $" (press Enter to keep {defaultPeer.Ip})";
        Console.Write($"Enter peer ip address{suggestion}: ");
        var input = Console.ReadLine();

        if (defaultPeer is not null && string.IsNullOrWhiteSpace(input)) {
            ip = defaultPeer.Ip;
            break;
        }

        if (!IPAddress.TryParse(input, out _)) {
            Extensions.WriteError($"Error: Could not parse the ip address \"{input}\"");
            continue;
        }
        ip = input!;
        break;
    }

    int peerPort;
    while (true) {
        var suggestion = defaultPeer is null ? "" : $" (press Enter to keep {defaultPeer.Port})";
        Console.Write($"Enter peer port{suggestion}: ");
        var input = Console.ReadLine();

        if (defaultPeer is not null && string.IsNullOrWhiteSpace(input)) {
            peerPort = defaultPeer.Port;
            break;
        }

        if (!int.TryParse(input, out peerPort) || peerPort is < 1 or > 65535) {
            Extensions.WriteError(portError, input ?? string.Empty);
            continue;
        }
        break;
    }

    return new Peer(ip, peerPort);
}
p2pService.AddPeer(GetPeer());

_ = p2pService.ListenAsync();


p2pService.SyncPeersAsync().GetAwaiter().GetResult();
p2pService.SyncChainAsync().GetAwaiter().GetResult();
p2pService.SyncMempoolAsync().GetAwaiter().GetResult();


var aliceWallet = walletManager.Wallets.First(w => w.Name == "Alice");
var bobWallet = walletManager.Wallets.First(w => w.Name == "Bob");
var illyaWallet = walletManager.Wallets.First(w => w.Name == "Illya");
var tomWallet = walletManager.Wallets.First(w => w.Name == "Tom");

// blockChain.MinePending(bobWallet.Address);
// blockChain.MinePending(illyaWallet.Address);
// blockChain.MinePending(illyaWallet.Address);
// blockChain.MinePending(aliceWallet.Address);
//
// blockChain.AddTransactions([
//     transactionService.CreateTransaction(bobWallet, illyaWallet.Address, 4),
//     transactionService.CreateTransaction(aliceWallet, tomWallet.Address, 23),
// ]);
//
//
// blockChain.MinePending(illyaWallet.Address);
//
// blockChain.AddTransactions([
//     transactionService.CreateTransaction(aliceWallet, bobWallet.Address, 1),
//     transactionService.CreateTransaction(bobWallet, tomWallet.Address, 19),
//     transactionService.CreateTransaction(tomWallet, bobWallet.Address, 16),
// ]);
//
// blockChain.MinePending(illyaWallet.Address);
//
// blockChain.AddTransactions([
//     transactionService.CreateTransaction(bobWallet, tomWallet.Address, 2),
//     transactionService.CreateTransaction(illyaWallet, aliceWallet.Address, 83),
//     transactionService.CreateTransaction(aliceWallet, illyaWallet.Address, 8),
//     transactionService.CreateTransaction(bobWallet, aliceWallet.Address, 17),
// ]);
//
// blockChain.MinePending(aliceWallet.Address);
// blockChain.MinePending(aliceWallet.Address);
//
// blockChain.AddTransactions([
//     transactionService.CreateTransaction(illyaWallet, tomWallet.Address, 43),
//     transactionService.CreateTransaction(illyaWallet, bobWallet.Address, 12),
//     transactionService.CreateTransaction(illyaWallet, aliceWallet.Address, 20),
// ]);
//
// blockChain.MinePending(bobWallet.Address);
// blockChain.MinePending(bobWallet.Address);
//



//
// DisplayAndAssert(true);
//
// blockChain.Chain[1].Data = "hacked data";
//
// DisplayAndAssert(false);

if (p2pService.PublicEndpoint is { } advertisedEndpoint) {
    Console.WriteLine($"Advertising this node as {advertisedEndpoint.Ip}:{advertisedEndpoint.Port}");
}
else {
    Extensions.WriteError("Warning: no routable address was detected. Set the advertised endpoint from the menu.");
}

Console.WriteLine("press any key to proceed to menu");
Console.ReadKey();

var actions = new MenuActions(blockChain, displayService, walletManager, p2pService);

var menu = new Menu(
    "Blockchain explorer",
    [
        "Get block by index",
        "Display difficulty history",
        "Display mempool",
        "Display whole chain",
        "Display all wallets\n",

        "Search transaction by id",
        "Search user occurences\n",

        "Add transaction to the pool",
        "Mine the block",
        "Validate the chain\n",

        "Create a new wallet",
        "Search wallets",
        "View wallet balance\n",

        "Verify transaction by id",
        "Show transaction verification report",
        "Run transaction security demo\n",

        "Sync blockchain",
        "Sync mempool\n",

        "Display peers",
        "Add peer",
        "Assign advertised endpoint for this node",
        "Sync peers",
        "Recover missing blocks\n",

        "Save blockchain & peers",
        "Load blockchain & peers\n",

        "Mining Benchmark\n",

        "Exit"
    ],
    [
        actions.GetBlockByIndex,
        actions.DisplayDifficultyHistory,
        () => {
            displayService.DisplayMempool(blockChain.Mempool);
            Extensions.Pause();

            return true;
        },
        actions.DisplayChain,
        actions.DisplayAllWallets,

        actions.SearchTransactionById,
        actions.SearchUserOccurences,
        actions.AddTransaction,
        () => {
            actions.SearchWallet(out var minerWallet, "Select wallet for miner-reward: ");

            if (blockChain.MinePending(minerWallet.Address).Verify(out var block, out var error)) {
                Extensions.WriteSuccess($"Block added, wallet \"{minerWallet.Address}\" receieved the mining reward");
                p2pService.BroadcastBlockAsync(block).GetAwaiter().GetResult(); // await synchronously
            }
            else {
                Extensions.WriteError($"Failed adding block: {error}");
            }
            Extensions.Pause();
            return true;
        },
        () => {
            var result = blockChain.FindFirstInvalidBlock();
            if (result.Verify(out var error)) {
                Extensions.WriteSuccess("The chain is valid");
            }
            else {
                Extensions.WriteError($"The chain is invalid because of block at index \"{error.blockIndex}\" and reason: {error.reason}");
            }

            Extensions.Pause();
            return true;
        },

        () => actions.CreateNewWallet(),
        () => actions.SearchWallet(out _),
        actions.DisplayWalletBalance,

        actions.VerifyTransactionById,
        actions.DisplayVerificationReport,
        actions.RunSecurityDemo,

        () => {
            p2pService.SyncChainAsync().GetAwaiter().GetResult();
            Extensions.Pause();

            return true;
        },
        () => {
            p2pService.SyncMempoolAsync().GetAwaiter().GetResult();
            Extensions.Pause();

            return true;
        },

        () => {
            Extensions.WriteSuccess("Connected peers:\n");

            var self = p2pService.PublicEndpoint;
            Console.WriteLine(self is null
                ? "This node    : no advertised endpoint"
                : $"This node    : {self.Ip}:{self.Port} (advertised)");
            Console.WriteLine();

            foreach (var peer in p2pService.ConnectedPeers) {
                Console.WriteLine($"{peer.Ip,-15}:{peer.Port}");
            }
            Extensions.Pause();
            return true;
        },
        () => {
            p2pService.AddPeer(GetPeer());
            Extensions.Pause();
            return true;
        },
        () => {
            var current = p2pService.PublicEndpoint;
            var header = current is null
                ? "No routable address was detected automatically. Enter the endpoint other nodes should use to reach this node"
                : $"Currently advertised: {current.Ip}:{current.Port}\nPress Enter to keep it, or enter a different endpoint";

            var endpoint = GetPeer(current, header);
            if (p2pService.AssignPublicPeer(endpoint)) {
                Extensions.WriteSuccess($"This node now advertises {endpoint.Ip}:{endpoint.Port}");
            }

            Extensions.Pause();
            return true;
        },
        () => {
            p2pService.SyncPeersAsync().GetAwaiter().GetResult();
            Extensions.Pause();

            return true;
        },
        () => {
            if (p2pService.ConnectedPeers.Count == 0) {
                Extensions.WriteError("No peers to recover blocks from");
                Extensions.Pause();
                return true;
            }

            var recovered = 0;
            foreach (var peer in p2pService.ConnectedPeers) {
                recovered += p2pService.RecoverMissingBlocksAsync(peer).GetAwaiter().GetResult();
            }

            Extensions.WriteSuccess($"Recovered {recovered} missing block(s)");
            Extensions.Pause();
            return true;
        },

        () => {
            try {
                savingService.Save(blockChain, p2pService);
                Extensions.WriteSuccess($"Blockchain & peers saved to:\n{savingService.SaveFilePath}");
            }
            catch (Exception ex) {
                Extensions.WriteError($"Failed to save: {ex.Message}");
            }

            Extensions.Pause();
            return true;
        },
        () => {
            if (savingService.TryLoad(blockChain, p2pService, out var error)) {
                Extensions.WriteSuccess($"Blockchain & peers loaded from:\n{savingService.SaveFilePath}");
            }
            else {
                Extensions.WriteError($"Failed to load: {error}");
            }

            Extensions.Pause();
            return true;
        },


        actions.MiningBenchmark,

        () => false
    ]);

menu.Invoke();
