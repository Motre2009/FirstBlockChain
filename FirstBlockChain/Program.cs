using FirstBlockChain.Models;
using FirstBlockChain.Services;
using System.Linq;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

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
            if (!env.chain.MinePending(env.alice.Address))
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
            if (!env.chain.MinePending(env.alice.Address))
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
            if (!env.chain.MinePending(env.alice.Address))
            {
                return false;
            }

            var transaction = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 10);
            env.chain.AddTransaction(transaction);
            if (!env.chain.MinePending(env.charlie.Address))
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

    private static bool MineBlocks(BlockChain chain, string minerAddress, int count) 
    {
        for (int i = 0; i < count; i++)
        {
            if (!chain.MinePending(minerAddress))
            {
                return false;
            }
        }

        return true;
    }
    private static bool TestDifficultyValidation()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 3)) return false;
            env.chain.Difficulty++;
            if (!MineBlocks(env.chain, env.bob.Address, 3)) return false;
            return env.chain.IsChainValid();
        }
        catch (Exception) 
        {
            return false;
        }
    }

    static void Main(string[] args)
    {
        var blockChain = new BlockChain(2);
        var displayService = new DisplayService();
        var transactionService = new TransactionService();
        var walletService = new WalletService();
        var balanceService = new BalanceService();

        var aliceWallet = walletService.CreateWallet("Alice");
        var bobWallet = walletService.CreateWallet("Bob");
        var charlieWallet = walletService.CreateWallet("Charlie");
        var wallets = new List<Wallet> { aliceWallet, bobWallet, charlieWallet };

        foreach (var wallet in wallets)
        {
            blockChain.MinePending(wallet.Address);
        }

        var listOfTransactions = new List<Transaction>
        {
            transactionService.CreateTransaction(aliceWallet, bobWallet.Address, 10),
            transactionService.CreateTransaction(bobWallet, charlieWallet.Address, 5),
            transactionService.CreateTransaction(charlieWallet, aliceWallet.Address, 2)
        };

        Console.WriteLine("------------MENU-------------");
        Console.WriteLine("1. Create a new transaction");
        Console.WriteLine("2. Add new block");
        Console.WriteLine("3. Display the blockchain");
        Console.WriteLine("4. Is the blockchain valid?");
        Console.WriteLine("5. Check balance");
        Console.WriteLine("6. Display mempool");
        Console.WriteLine("7. Security Audit");
        Console.WriteLine("8. Exit");
        var enter = Console.ReadLine();

        while (enter != "8")
        {
            switch (enter)
            {
                case "1":
                    Console.WriteLine("Enter sender:");
                    var senderName = Console.ReadLine();
                    var sender = wallets.FirstOrDefault(w => w.Name == senderName);
                    if (sender == null && !string.IsNullOrWhiteSpace(senderName))
                    {
                        sender = walletService.CreateWallet(senderName);
                        wallets.Add(sender);
                    }
                    Console.WriteLine("Enter receiver:");
                    var receiverName = Console.ReadLine();
                    var receiver = wallets.FirstOrDefault(w => w.Name == receiverName);
                    if (receiver == null && !string.IsNullOrWhiteSpace(receiverName))
                    {
                        receiver = walletService.CreateWallet(receiverName);
                        wallets.Add(receiver);
                    }

                    Console.WriteLine("Enter amount:");
                    decimal.TryParse(Console.ReadLine(), out var amount);

                    if (sender == null || receiver == null || amount <= 0)
                    {
                        Console.WriteLine("Wrong data. Transaction was not created.");
                        break;
                    }

                    if (!balanceService.HasSufficientBalance(sender.Address, amount, blockChain.Chain, listOfTransactions))
                    {
                        Console.WriteLine("Insufficient balance. Transaction was not created.");
                        break;
                    }

                    var transaction = transactionService.CreateTransaction(sender, receiver.Address, amount);
                    blockChain.AddTransaction(transaction);
                    Console.WriteLine("Transaction added to mempool.");
                    break;
                case "2":
                    Console.WriteLine("Enter miner name:");
                    var minerName = Console.ReadLine();
                    var miner = wallets.FirstOrDefault(w => w.Name == minerName);

                    if (miner == null)
                    {
                        Console.WriteLine("Miner not found.");
                        break;
                    }

                    try
                    {
                        blockChain.MinePending(miner.Address);
                    }
                    catch (ArgumentException ex)
                    {
                        Console.WriteLine($"Block not added: {ex.Message}");
                        listOfTransactions.Clear();
                    }
                    break;
                case "3":
                    displayService.DisplayBlockChain(blockChain);
                    break;
                case "4":
                    Console.WriteLine($"Is valid: {blockChain.IsChainValid()}");
                    break;
                case "5":
                    Console.WriteLine("Enter wallet name to check balance:");
                    var walletName = Console.ReadLine();
                    var wallet = wallets.FirstOrDefault(w => w.Name == walletName);
                    if (wallet != null)
                    {
                        var balance = balanceService.GetBalance(wallet.Address, blockChain.Chain);
                        Console.WriteLine($"Balance of {wallet.Name}: {balance}");
                    }
                    else
                    {
                        Console.WriteLine("Wallet not found.");
                    }
                    break;
                case "6":
                    displayService.DisplayMempool(blockChain.Mempool);
                    break;
                case "7":
                    RunAudit();
                    break;
                default:
                    Console.WriteLine("Invalid option. Please try again.");
                    break;
            }
            Console.WriteLine("------------MENU-------------");
            Console.WriteLine("1. Create a new transaction");
            Console.WriteLine("2. Add new block");
            Console.WriteLine("3. Display the blockchain");
            Console.WriteLine("4. Is the blockchain valid?");
            Console.WriteLine("5. Check balance");
            Console.WriteLine("6. Display mempool");
            Console.WriteLine("7. Security Audit");
            Console.WriteLine("8. Exit");
            enter = Console.ReadLine();
        }
    }
}
