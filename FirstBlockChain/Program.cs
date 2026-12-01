using FirstBlockChain.Models;
using FirstBlockChain.Services;
using System.Linq;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Globalization;

namespace FirstBlockChain;

internal class Program
{
    private static void RunAudit()
    {
        var checks = new List<(string name, Func<bool> test)>()
    {
        ("Insufficient balance", TestInsufficientBalance),
        ("Double spending", TestDoubleSpending),
        ("Fake Coinbase", TestFakeCoinbase),
        ("Invalid sender", TestInvalidSender),
        ("Replay attack", TestReplayAttack),
        ("Difficulty validation", TestDifficultyValidation),
    };

        var results = new List<(string name, bool result)>();
        var originalOut = Console.Out;

        try
        {
            Console.SetOut(TextWriter.Null);

            foreach (var check in checks)
            {
                var result = false;
                try
                {
                    result = check.test();
                }
                catch (Exception)
                {
                    result = false;
                }

                results.Add((check.name, result));
            }
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        Console.WriteLine("========== SECURITY AUDIT ==========");

        foreach (var item in results)
        {
            Console.WriteLine($"{item.name,-24}{(item.result ? "PASS" : "FAIL")}");
        }

        var passed = results.Count(r => r.result);
        var total = results.Count;

        Console.WriteLine("====================================");
        Console.WriteLine($"Security score: {passed}/{total} ({(double)passed / total * 100:F0}%)");
    }
    private static (BlockChain chain, TransactionService transactionService, WalletService walletService, BalanceService balanceService, Wallet alice, Wallet bob, Wallet charlie) CreateTestEnvironment()
    {
        var blockChain = new BlockChain(2);
        var transactionService = new TransactionService();
        var walletService = new WalletService();
        var balanceService = new BalanceService();

        var aliceWallet = walletService.CreateWallet("Alice");
        var bobWallet = walletService.CreateWallet("Bob");
        var charlieWallet = walletService.CreateWallet("Charlie");

        return (blockChain, transactionService, walletService, balanceService, aliceWallet, bobWallet, charlieWallet);
    }
    private static bool MineBlocks(BlockChain chain, string minerAddress, int count) 
    {
        for (int i = 0; i < count; i++)
        {
            if (!chain.MinePending(minerAddress).success)
            {
                return false;
            }
        }

        return true;
    }
    private static bool TestInsufficientBalance()
    {
        var env = CreateTestEnvironment();

        try
        {
            var transaction = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 50);
            env.chain.AddTransaction(transaction);
            return env.chain.Mempool.Count == 0;
        }
        catch (Exception ex)
        {
            return env.chain.Mempool.Count == 0;
        }
    }
    private static bool TestDoubleSpending()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 1))
            {
                return false;
            }

            for (int i = 0; i < 4; i++)
            {
                try
                {
                    var transaction = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 10);
                    env.chain.AddTransaction(transaction);
                }
                catch (Exception) { }
            }

            var balance = env.balanceService.GetBalance(env.alice.Address, env.chain.Chain);
            var sum = env.chain.Mempool.transactionsPending.Sum(t => t.Amount);
            return sum <= balance;
        }
        catch (Exception)
        {
            return false;
        }
    }
    private static bool TestFakeCoinbase()
    {
        var env = CreateTestEnvironment();

        try
        {
            var transaction = Transaction.CreateCoinbaseTransaction(env.charlie.Address, 1000);

            try
            {
                env.chain.AddTransaction(transaction);
                return false;
            }
            catch (Exception) { }

            if (env.chain.Mempool.Count == 0 && env.balanceService.GetBalance(env.charlie.Address, env.chain.Chain) == 0)
                return true;
            else
                return false;
        }
        catch (Exception)
        {
            return false;
        }
    }
    private static bool TestInvalidSender()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 1))
            {
                return false;
            }

            var transaction = new Transaction(env.alice.Address, env.bob.Address, 10);
            transaction.SenderPublicKey = env.alice.PublicKey;
            transaction.Signature = env.bob.Sign(transaction.GetDataToSign());

            try
            {
                env.chain.AddTransaction(transaction);
                return false;
            }
            catch (Exception)
            { }

            return env.chain.Mempool.Count == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
    private static bool TestReplayAttack()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 1))
            {
                return false;
            }

            var transaction = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 10);
            env.chain.AddTransaction(transaction);
            if (!MineBlocks(env.chain, env.charlie.Address, 1))
            {
                return false;
            }
            if (env.chain.Mempool.Count != 0) 
            { 
                return false; 
            }

            try 
            {
                env.chain.AddTransaction(transaction);
                return false;
            } 
            catch (Exception) 
            { }

            return env.chain.Mempool.Count == 0;
        }
        catch (Exception) 
        {
            return false;
        }
    }
    private static bool TestDifficultyValidation()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 3)) return false;
            env.chain.Difficulty++;
            if (!MineBlocks(env.chain, env.bob.Address, 3)) return false;
            return env.chain.IsChainValid(env.chain.Chain);
        }
        catch (Exception) 
        {
            return false;
        }
    }

    static async Task Main(string[] args)
    {
        Console.WriteLine("Enter port:");
        var port = int.Parse(Console.ReadLine());

        var blockChain = new BlockChain(2);
        blockChain.FilePath = $"blockchain_{port}.json";
        if (blockChain.LoadFromFile())
            Console.WriteLine($"Loaded {blockChain.Chain.Count} blocks from file.");
        else
            Console.WriteLine("No valid saved chain, starting new.");
        var displayService = new DisplayService();
        var transactionService = new TransactionService();
        var walletService = new WalletService();
        var balanceService = new BalanceService();
        var p2pService = new P2PService(blockChain, port);

        Console.WriteLine("Enter other node port:");
        var connectedPort = int.Parse(Console.ReadLine());

        p2pService.AddPeer("127.0.0.1", connectedPort);
        _ = p2pService.ListenAsync();
        await p2pService.SyncAllAsync();

        var aliceWallet = walletService.CreateWallet("Alice");
        var bobWallet = walletService.CreateWallet("Bob");
        var charlieWallet = walletService.CreateWallet("Charlie");
        var wallets = new List<Wallet> { aliceWallet, bobWallet, charlieWallet };
        var activeWallet = aliceWallet;

        void PrintMenu()
        {
            Console.WriteLine("------------MENU-------------");
            Console.WriteLine($"Active wallet: {activeWallet.Name} ({activeWallet.Address})");
            Console.WriteLine("1. Send coins");
            Console.WriteLine("2. Mine block");
            Console.WriteLine("3. Display the blockchain");
            Console.WriteLine("4. Is the blockchain valid?");
            Console.WriteLine("5. Create new wallet");
            Console.WriteLine("6. Choose an active wallet");
            Console.WriteLine("7. Show balance");
            Console.WriteLine("8. Display mempool");
            Console.WriteLine("9. Security Audit");
            Console.WriteLine("10. Sync with network");
            Console.WriteLine("11. Transaction history");
            Console.WriteLine("12. Show peers");
            Console.WriteLine("13. Blockchain state");
            Console.WriteLine("14. Exit");
        }

        PrintMenu();
        var enter = Console.ReadLine();

        
        while (enter != "14")
        {
            switch (enter)
            {
                case "1":
                    {
                        Console.WriteLine("Enter receiver address:");
                        var receiverInput = Console.ReadLine()?.Trim();
                        if (string.IsNullOrWhiteSpace(receiverInput))
                        {
                            Console.WriteLine("Receiver cannot be empty.");
                            break;
                        }

                        var localReceiver = wallets.FirstOrDefault(w => w.Name == receiverInput);
                        var receiverAddress = localReceiver != null ? localReceiver.Address : receiverInput;

                        if (receiverAddress == activeWallet.Address)
                        {
                            Console.WriteLine("You cannot send coins to yourself.");
                            break;
                        }

                        Console.WriteLine("Enter amount:");
                        var amountText = Console.ReadLine()?.Trim().Replace(',', '.');
                        if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                        {
                            Console.WriteLine("Wrong amount.");
                            break;
                        }

                        var confirmedBalance = balanceService.GetBalance(activeWallet.Address, blockChain.Chain);
                        var spent = blockChain.Mempool.transactionsPending.Where(t => t.From == activeWallet.Address).Sum(t => t.Amount);
                        if (amount > confirmedBalance - spent)
                        {
                            Console.WriteLine($"Insufficient funds. Available: {confirmedBalance - spent}");
                            break;
                        }

                        try
                        {
                            var newTransaction = transactionService.CreateTransaction(activeWallet, receiverAddress, amount);
                            blockChain.AddTransaction(newTransaction);
                            await p2pService.BroadcastTransaction(newTransaction);
                            Console.WriteLine("Transaction added to mempool and sent to the network.");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine(ex.Message);
                        }
                        break;
                    }
                case "2":
                    {
                        Console.WriteLine($"Mining block for {activeWallet.Name}...");
                        try
                        {
                            var mined = blockChain.MinePending(activeWallet.Address);
                            if (mined.success)
                            {
                                Console.WriteLine($"Block {mined.data.Index} added successfully.");
                                await p2pService.BroadcastBlock(mined.data);
                            }
                            else
                            {
                                Console.WriteLine("Block was not mined.");
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"Block not added: {ex.Message}");
                        }
                        break;
                    }
                case "3":
                    displayService.DisplayBlockChain(blockChain);
                    break;
                case "4":
                    Console.WriteLine($"Is valid: {blockChain.IsChainValid(blockChain.Chain)}");
                    break;
                case "5":
                    Console.WriteLine("Enter wallet name:");
                    var nameOfWallet = Console.ReadLine();
                    if (!string.IsNullOrWhiteSpace(nameOfWallet)) 
                    {
                        if (wallets.Exists(w => w.Name == nameOfWallet))
                        {
                            Console.WriteLine("This wallet was already created.");
                            break;
                        }
                        var result = walletService.CreateWallet(nameOfWallet);
                        wallets.Add(result);
                        Console.WriteLine($"{result.Name} was added successfully with address: {result.Address}.");
                    }
                    break;
                case "6":
                    for (int i = 0; i < wallets.Count; i++)
                    {
                        Console.WriteLine($"{i + 1}. {wallets[i].Name} | {wallets[i].Address}");
                    }
                    Console.WriteLine("Enter wallet number:");
                    if (!int.TryParse(Console.ReadLine(), out var walletNumber) || walletNumber < 1 || walletNumber > wallets.Count)
                    {
                        Console.WriteLine("Wrong number.");
                        break;
                    }
                    activeWallet = wallets[walletNumber - 1];
                    Console.WriteLine($"Active wallet: {activeWallet.Name}");
                    break;
                case "7":
                    {
                        var confirmed = balanceService.GetBalance(activeWallet.Address, blockChain.Chain);
                        var pendingOut = blockChain.Mempool.transactionsPending.Where(t => t.From == activeWallet.Address).Sum(t => t.Amount);
                        Console.WriteLine($"Wallet: {activeWallet.Name}");
                        Console.WriteLine($"Confirmed balance: {confirmed}");
                        Console.WriteLine($"Available balance: {confirmed - pendingOut}");
                        break;
                    }
                case "8":
                    displayService.DisplayMempool(blockChain.Mempool);
                    break;
                case "9":
                    RunAudit();
                    break;
                case "10":
                    _ = p2pService.SyncAllAsync();
                    break;
                case "11":
                    {
                        var myAddress = activeWallet.Address;
                        var anyTransactions = false;
                        foreach (var historyBlock in blockChain.Chain)
                        {
                            foreach (var tx in historyBlock.Transactions)
                            {
                                if (tx.From != myAddress && tx.To != myAddress) continue;
                                anyTransactions = true;
                                var sign = tx.To == myAddress ? "+" : "-";
                                Console.WriteLine($"[block {historyBlock.Index}] {sign}{tx.Amount} | {tx.From} -> {tx.To}");
                            }
                        }
                        foreach (var tx in blockChain.Mempool.transactionsPending)
                        {
                            if (tx.From != myAddress && tx.To != myAddress) continue;
                            anyTransactions = true;
                            var sign = tx.To == myAddress ? "+" : "-";
                            Console.WriteLine($"[pending] {sign}{tx.Amount} | {tx.From} -> {tx.To}");
                        }
                        if (!anyTransactions) Console.WriteLine("No transactions.");
                        break;
                    }
                case "12":
                    {
                        var peers = p2pService.GetPeers();
                        if (peers.Count == 0)
                        {
                            Console.WriteLine("No peers.");
                        }
                        else
                        {
                            foreach (var peerAddress in peers)
                            {
                                Console.WriteLine(peerAddress);
                            }
                        }
                        break;
                    }
                case "13":
                    {
                        var lastBlock = blockChain.Chain.Last();
                        Console.WriteLine($"Blocks: {blockChain.Chain.Count}");
                        Console.WriteLine($"Last block: #{lastBlock.Index} {lastBlock.Hash}");
                        Console.WriteLine($"Difficulty: {blockChain.Difficulty}");
                        Console.WriteLine($"Pending transactions: {blockChain.Mempool.Count}");
                        Console.WriteLine($"Peers: {p2pService.GetPeers().Count}");
                        Console.WriteLine($"Chain valid: {blockChain.IsChainValid(blockChain.Chain)}");
                        break;
                    }
                default:
                    Console.WriteLine("Invalid option. Please try again.");
                    break;
            }
            
            PrintMenu();
            enter = Console.ReadLine();
        }
    }
}
