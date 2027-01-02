using FirstBlockChain.Models;
using FirstBlockChain.Services;
using System.Linq;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Globalization;
using System.Diagnostics;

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
        ("Owner forgery (Bob key)", TestOwnerForgeryWithOwnKey),
        ("Verification center", TestVerificationCenter),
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
                    var transaction = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 20);
                    env.chain.AddTransaction(transaction);
                }
                catch (Exception) { }
            }

            var balance = env.balanceService.GetBalance(env.alice.Address, env.chain.Chain);
            var pending = env.chain.Mempool.transactionsPending;
            var sum = pending.Sum(t => t.Amount);
            return pending.Count == 1 && sum <= balance;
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
    private static bool TestOwnerForgeryWithOwnKey()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 1))
            {
                return false;
            }

            var transaction = new Transaction(env.alice.Address, env.bob.Address, 10)
            {
                SenderPublicKey = env.bob.PublicKey
            };
            transaction.Signature = env.bob.Sign(transaction.GetDataToSign());

            try
            {
                env.chain.AddTransaction(transaction);
                return false;
            }
            catch (Exception)
            {
            }

            return env.chain.Mempool.Count == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TestVerificationCenter()
    {
        var env = CreateTestEnvironment();
        try
        {
            if (!MineBlocks(env.chain, env.alice.Address, 1))
            {
                return false;
            }

            var center = new TransactionVerificationCenter();

            var valid = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 5);
            var validResult = center.SubmitTransaction(env.chain, valid);
            if (!validResult.IsValid)
            {
                return false;
            }

            var tampered = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 5);
            tampered.Amount = 10;
            var tamperedResult = center.SubmitTransaction(env.chain, tampered);
            if (tamperedResult.IsValid)
            {
                return false;
            }

            var missingSignature = env.transactionService.CreateTransaction(env.alice, env.bob.Address, 5);
            missingSignature.Signature = Array.Empty<byte>();
            var missingResult = center.SubmitTransaction(env.chain, missingSignature);
            if (missingResult.IsValid)
            {
                return false;
            }

            var mempoolIds = env.chain.GetMempoolSnapshot().Select(t => t.Id).ToHashSet();
            var chainIds = env.chain.GetChainSnapshot()
                .SelectMany(b => b.Transactions)
                .Select(t => t.Id)
                .ToHashSet();

            if (!mempoolIds.Contains(valid.Id))
            {
                return false;
            }

            if (mempoolIds.Contains(tampered.Id) || chainIds.Contains(tampered.Id))
            {
                return false;
            }

            if (mempoolIds.Contains(missingSignature.Id) || chainIds.Contains(missingSignature.Id))
            {
                return false;
            }

            var validLookup = center.VerifyById(valid.Id);
            var tamperedLookup = center.VerifyById(tampered.Id);
            var missingLookup = center.VerifyById(missingSignature.Id);

            if (validLookup == null || !validLookup.IsValid)
            {
                return false;
            }

            if (tamperedLookup == null || tamperedLookup.IsValid)
            {
                return false;
            }

            if (missingLookup == null || missingLookup.IsValid)
            {
                return false;
            }

            var report = center.GetReport();
            return report.TotalChecked == 3 && report.Accepted == 1 && report.Rejected == 2;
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

    private static void PrintInvalidBlock(BlockChain chain)
    {
        var (block, reason) = chain.FindFirstInvalidBlock();
        if (reason == null)
        {
            Console.WriteLine("First invalid block: none");
            return;
        }

        Console.WriteLine(block != null
            ? $"First invalid block: #{block.Index}"
            : "First invalid block: not available");
        Console.WriteLine($"Reason: {reason}");
    }

    private static void RunAddBlockCase(
        string title,
        BlockChain chain,
        List<Transaction> transactions,
        string minerAddress)
    {
        Console.WriteLine();
        Console.WriteLine($"--- {title} ---");

        var blocksBefore = chain.GetChainSnapshot().Count;
        var pendingBefore = chain.GetMempoolSnapshot().Count;
        var result = chain.AddBlock(transactions, minerAddress);
        var blocksAfter = chain.GetChainSnapshot().Count;
        var pendingAfter = chain.GetMempoolSnapshot().Count;

        Console.WriteLine($"Success: {result.success}");
        Console.WriteLine($"Reason: {(string.IsNullOrEmpty(result.reason) ? "(none)" : result.reason)}");
        Console.WriteLine($"Blocks before: {blocksBefore}, after: {blocksAfter}");
        Console.WriteLine($"Mining started: {(result.success ? "yes" : "no")}");

        if (result.block != null)
        {
            var coinbaseCount = result.block.Transactions.Count(t => t.IsCoinbase);
            Console.WriteLine($"Block #{result.block.Index}: {result.block.Transactions.Count} transactions ({coinbaseCount} coinbase + {result.block.Transactions.Count - coinbaseCount} user)");
        }

        Console.WriteLine($"Mempool before: {pendingBefore}, after: {pendingAfter}");
    }

    private static void RunSafeBlockCreationDemo()
    {
        Console.WriteLine("========== SAFE BLOCK CREATION DEMO ==========");

        var demoChain = new BlockChain(1);
        var transactionService = new TransactionService();
        var walletService = new WalletService();
        var balanceService = new BalanceService();
        var alice = walletService.CreateWallet("Alice");
        var bob = walletService.CreateWallet("Bob");
        var charlie = walletService.CreateWallet("Charlie");

        Console.WriteLine("Setup: mining rewards for Alice and Charlie...");
        if (!demoChain.MinePending(alice.Address).success || !demoChain.MinePending(charlie.Address).success)
        {
            Console.WriteLine("Could not fund demo wallets.");
            return;
        }

        var confirmedTransaction = transactionService.CreateTransaction(alice, bob.Address, 1);
        demoChain.AddTransaction(confirmedTransaction);
        Console.WriteLine("Setup: confirming one transaction...");
        if (!demoChain.MinePending("SetupMiner").success)
        {
            Console.WriteLine("Could not confirm the setup transaction.");
            return;
        }

        Console.WriteLine($"Setup complete: blocks = {demoChain.GetChainSnapshot().Count}, Alice balance = {balanceService.GetBalance(alice.Address, demoChain.GetChainSnapshot())}, Charlie balance = {balanceService.GetBalance(charlie.Address, demoChain.GetChainSnapshot())}");
        Console.WriteLine($"Confirmed transaction Id: {confirmedTransaction.Id}");

        var pendingTransactions = new List<Transaction>();
        for (int i = 0; i < 3; i++)
        {
            var transaction = transactionService.CreateTransaction(alice, bob.Address, 1);
            demoChain.AddTransaction(transaction);
            pendingTransactions.Add(transaction);
        }
        for (int i = 0; i < 2; i++)
        {
            var transaction = transactionService.CreateTransaction(charlie, bob.Address, 1);
            demoChain.AddTransaction(transaction);
            pendingTransactions.Add(transaction);
        }
        Console.WriteLine($"Pending transactions in mempool: {demoChain.GetMempoolSnapshot().Count} (3 from Alice, 2 from Charlie)");

        var invalidTransaction = transactionService.CreateTransaction(charlie, bob.Address, 2);
        invalidTransaction.Amount = 3;
        var invalidList = pendingTransactions.Take(4).ToList();
        invalidList.Add(invalidTransaction);
        RunAddBlockCase("5 transactions with one invalid signature", demoChain, invalidList, bob.Address);

        var duplicateList = pendingTransactions.Take(4).ToList();
        duplicateList.Add(pendingTransactions[0]);
        RunAddBlockCase("Duplicate transaction Id inside the block", demoChain, duplicateList, bob.Address);

        var confirmedList = new List<Transaction> { confirmedTransaction };
        confirmedList.AddRange(pendingTransactions.Take(4));
        RunAddBlockCase("Transaction already confirmed in the blockchain", demoChain, confirmedList, bob.Address);

        RunAddBlockCase("Valid block with 5 transactions plus coinbase reward", demoChain, pendingTransactions.ToList(), bob.Address);
        Console.WriteLine($"Chain valid: {demoChain.IsValid()}");
    }

    private static string DescribeVerification(TransactionVerificationResult? result)
    {
        if (result == null)
        {
            return "Not found";
        }

        return result.IsValid ? "Valid" : $"Invalid - {result.Reason}";
    }

    private static void RunWalletSecurityDemo(bool allowLookup = false)
    {
        Console.WriteLine("========== WALLET SECURITY ==========");

        var chain = new BlockChain(1);
        var walletService = new WalletService();
        var transactionService = new TransactionService();
        var balanceService = new BalanceService();
        var center = new TransactionVerificationCenter();

        var alice = walletService.CreateWallet("Alice");
        var bob = walletService.CreateWallet("Bob");
        var charlie = walletService.CreateWallet("Charlie");
        var dave = walletService.CreateWallet("Dave");
        var wallets = new List<Wallet> { alice, bob, charlie, dave };

        Console.WriteLine();
        Console.WriteLine("--- 1. Wallets and search by address ---");
        foreach (var wallet in wallets)
        {
            Console.WriteLine($"{wallet.Name} | {wallet.Address}");
        }

        var foundAlice = walletService.FindByAddress(wallets, alice.Address);
        Console.WriteLine($"Search {alice.Address}: {(foundAlice != null ? $"found {foundAlice.Name}" : "not found")}");
        const string unknownAddress = "UNKNOWN000";
        var foundUnknown = walletService.FindByAddress(wallets, unknownAddress);
        Console.WriteLine($"Search {unknownAddress}: {(foundUnknown != null ? $"found {foundUnknown.Name}" : "not found")}");

        Console.WriteLine();
        Console.WriteLine("--- 2. Funding isolated test chain ---");
        foreach (var wallet in wallets)
        {
            var funding = chain.MinePending(wallet.Address);
            if (!funding.success)
            {
                Console.WriteLine($"Could not fund {wallet.Name}.");
                return;
            }
        }

        Console.WriteLine($"Test chain blocks: {chain.GetChainSnapshot().Count} (genesis + {wallets.Count} reward blocks)");
        foreach (var wallet in wallets)
        {
            Console.WriteLine($"{wallet.Name} balance: {balanceService.GetBalance(wallet.Address, chain.GetChainSnapshot())}");
        }

        Console.WriteLine();
        Console.WriteLine("--- 3. Valid signed transactions between different users ---");
        var validPlans = new (string Label, Transaction Transaction)[]
        {
            ("Alice -> Bob", transactionService.CreateTransaction(alice, bob.Address, 5)),
            ("Bob -> Charlie", transactionService.CreateTransaction(bob, charlie.Address, 7)),
            ("Charlie -> Dave", transactionService.CreateTransaction(charlie, dave.Address, 3)),
            ("Dave -> Alice", transactionService.CreateTransaction(dave, alice.Address, 4)),
            ("Bob -> Dave", transactionService.CreateTransaction(bob, dave.Address, 6))
        };

        int number = 1;
        foreach (var plan in validPlans)
        {
            var tx = plan.Transaction;
            var signatureValid = walletService.VerifySignature(tx.SenderPublicKey, tx.GetDataToSign(), tx.Signature);
            var submitResult = center.SubmitTransaction(chain, tx);
            var lookupResult = center.VerifyById(tx.Id);

            Console.WriteLine($"#{number++} {plan.Label} | amount {tx.Amount} | Id {tx.Id}");
            Console.WriteLine($"   Digital signature valid: {signatureValid}");
            Console.WriteLine($"   Submitted: {DescribeVerification(submitResult)}");
            Console.WriteLine($"   Verify by Id: {DescribeVerification(lookupResult)}");
        }

        Console.WriteLine($"Mempool after valid submissions: {chain.GetMempoolSnapshot().Count}");
        var miningResult = chain.MinePending(dave.Address);
        Console.WriteLine($"Mined block: success={miningResult.success}, transactions={miningResult.data?.Transactions.Count}");
        var confirmedIds = chain.GetChainSnapshot()
            .SelectMany(b => b.Transactions)
            .Select(t => t.Id)
            .ToHashSet();
        Console.WriteLine($"All 5 valid transactions confirmed: {validPlans.All(p => confirmedIds.Contains(p.Transaction.Id))}");
        Console.WriteLine($"Mempool after mining: {chain.GetMempoolSnapshot().Count}");
        foreach (var wallet in wallets)
        {
            Console.WriteLine($"{wallet.Name} balance: {balanceService.GetBalance(wallet.Address, chain.GetChainSnapshot())}");
        }

        var rejectedIds = new List<string>();

        TransactionVerificationResult SubmitForCheck(string title, Transaction tx)
        {
            var submitResult = center.SubmitTransaction(chain, tx);
            var lookupResult = center.VerifyById(tx.Id);
            Console.WriteLine(title);
            Console.WriteLine($"   Id: {tx.Id}");
            Console.WriteLine($"   Submitted: {DescribeVerification(submitResult)}");
            Console.WriteLine($"   Verify by Id: {DescribeVerification(lookupResult)}");
            if (!submitResult.IsValid && !rejectedIds.Contains(tx.Id))
            {
                rejectedIds.Add(tx.Id);
            }

            return submitResult;
        }

        Console.WriteLine();
        Console.WriteLine("--- 4. Tampering with data after signing ---");
        var tamperedAmount = transactionService.CreateTransaction(alice, bob.Address, 2);
        tamperedAmount.Amount = 20;
        SubmitForCheck("Changed amount (Alice -> Bob):", tamperedAmount);

        var tamperedRecipient = transactionService.CreateTransaction(alice, bob.Address, 2);
        tamperedRecipient.To = charlie.Address;
        SubmitForCheck("Changed recipient (Alice -> Bob became Alice -> Charlie):", tamperedRecipient);

        var missingSignature = transactionService.CreateTransaction(alice, bob.Address, 2);
        missingSignature.Signature = Array.Empty<byte>();
        SubmitForCheck("Missing signature:", missingSignature);

        var mempoolAfterRejected = chain.GetMempoolSnapshot();
        Console.WriteLine($"Mempool after rejected submissions: {mempoolAfterRejected.Count}");

        Console.WriteLine();
        Console.WriteLine("--- 5. Owner forgery (Level 3) ---");
        Console.WriteLine("Threat model: Bob knows Alice's public address and has his own key pair.");

        var bobOwnKeySpoof = new Transaction(alice.Address, bob.Address, 1)
        {
            SenderPublicKey = bob.PublicKey
        };
        bobOwnKeySpoof.Signature = bob.Sign(bobOwnKeySpoof.GetDataToSign());
        SubmitForCheck("Bob claims From=Alice, inserts his own public key, signs with his private key:", bobOwnKeySpoof);

        var bobAliceKeySpoof = new Transaction(alice.Address, bob.Address, 1)
        {
            SenderPublicKey = alice.PublicKey
        };
        bobAliceKeySpoof.Signature = bob.Sign(bobAliceKeySpoof.GetDataToSign());
        SubmitForCheck("Bob claims From=Alice, inserts Alice's public key, signs with his private key:", bobAliceKeySpoof);

        var trueAliceTransaction = transactionService.CreateTransaction(alice, charlie.Address, 2);
        Console.WriteLine("A real transaction from Alice (signed with Alice's private key):");
        Console.WriteLine($"   Id: {trueAliceTransaction.Id}");
        Console.WriteLine($"   Submitted: {DescribeVerification(center.SubmitTransaction(chain, trueAliceTransaction))}");
        Console.WriteLine($"   Verify by Id: {DescribeVerification(center.VerifyById(trueAliceTransaction.Id))}");

        var mempoolAfterTrueAlice = chain.GetMempoolSnapshot();
        var allMempoolIds = mempoolAfterTrueAlice.Select(t => t.Id).ToHashSet();
        var allChainIds = chain.GetChainSnapshot()
            .SelectMany(b => b.Transactions)
            .Select(t => t.Id)
            .ToHashSet();

        Console.WriteLine($"Mempool now: {mempoolAfterTrueAlice.Count} (true Alice transaction is waiting)");
        Console.WriteLine($"True Alice transaction in mempool: {allMempoolIds.Contains(trueAliceTransaction.Id)}");
        Console.WriteLine($"Rejected transactions in mempool: {rejectedIds.Count(id => allMempoolIds.Contains(id))}");
        Console.WriteLine($"Rejected transactions in blockchain: {rejectedIds.Count(id => allChainIds.Contains(id))}");

        Console.WriteLine();
        Console.WriteLine("--- 6. Verification center report ---");
        var report = center.GetReport();
        Console.WriteLine($"Total checked: {report.TotalChecked}");
        Console.WriteLine($"Accepted: {report.Accepted}");
        Console.WriteLine($"Rejected: {report.Rejected}");
        Console.WriteLine("Rejected transactions stored in the center:");
        foreach (var id in rejectedIds)
        {
            Console.WriteLine($"   {id} -> {DescribeVerification(center.VerifyById(id))}");
        }

        if (allowLookup)
        {
            Console.WriteLine();
            Console.WriteLine("--- Transaction lookup by Id (press Enter to finish) ---");
            while (true)
            {
                Console.Write("Enter transaction Id: ");
                var id = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(id))
                {
                    break;
                }

                Console.WriteLine(DescribeVerification(center.VerifyById(id.Trim())));
            }
        }

        Console.WriteLine($"Test chain valid: {chain.IsValid()}");
        Console.WriteLine($"Test chain file path: {(string.IsNullOrWhiteSpace(chain.FilePath) ? "(none - in-memory only)" : chain.FilePath)}");
        Console.WriteLine("========== END WALLET SECURITY ==========");
    }

    private static void RunMempoolLimitsDemo()
    {
        Console.WriteLine("========== MEMPOOL LIMITS DEMO ==========");
        var currentTime = DateTime.UtcNow;
        var chain = new BlockChain(1, utcNow: () => currentTime);
        var walletService = new WalletService();
        var transactionService = new TransactionService();
        var balanceService = new BalanceService();
        var alice = walletService.CreateWallet("Alice");
        var bob = walletService.CreateWallet("Bob");

        if (!chain.MinePending(alice.Address).success)
        {
            Console.WriteLine("Could not fund Alice.");
            return;
        }

        Console.WriteLine($"Demo clock: {currentTime:O}");
        Console.WriteLine($"Alice balance: {balanceService.GetBalance(alice.Address, chain.GetChainSnapshot())}");

        Console.WriteLine();
        Console.WriteLine("--- 1. Maximum 3 unconfirmed outgoing transactions per wallet ---");
        var accepted = 0;
        var rejected = 0;
        var fourthReason = string.Empty;
        for (int i = 1; i <= 4; i++)
        {
            var tx = transactionService.CreateTransaction(alice, bob.Address, 1);
            try
            {
                chain.SubmitTransaction(tx);
                accepted++;
                Console.WriteLine($"Attempt #{i}: accepted {tx.Id}");
            }
            catch (Exception ex)
            {
                rejected++;
                if (i == 4)
                {
                    fourthReason = ex.Message;
                }
                Console.WriteLine($"Attempt #{i}: rejected {tx.Id} - {ex.Message}");
            }
        }
        var fourthRejected = accepted == 3 && rejected == 1 && fourthReason.Contains("limit", StringComparison.OrdinalIgnoreCase);
        Console.WriteLine($"Pending after 4 attempts: {chain.GetMempoolSnapshot().Count} (accepted: {accepted}, rejected: {rejected})");
        Console.WriteLine($"Fourth transaction rejected by wallet limit: {fourthRejected}");

        Console.WriteLine();
        Console.WriteLine("--- 2. Expiration after 2 minutes in the mempool ---");
        currentTime = currentTime.AddMinutes(2).AddSeconds(1);
        Console.WriteLine($"Advanced demo clock by 2 minutes 1 second: {currentTime:O}");
        var afterExpiry = chain.GetMempoolSnapshot();
        var expiredRemoved = afterExpiry.Count == 0;
        Console.WriteLine($"Pending after expiry check: {afterExpiry.Count}");
        Console.WriteLine($"Expired transactions removed: {expiredRemoved}");

        Console.WriteLine();
        Console.WriteLine("--- 3. Replay of a confirmed transaction ---");
        var confirmedTransaction = transactionService.CreateTransaction(alice, bob.Address, 2);
        chain.SubmitTransaction(confirmedTransaction);
        if (!chain.MinePending(bob.Address).success)
        {
            Console.WriteLine("Could not confirm the transaction.");
            return;
        }
        Console.WriteLine($"Confirmed transaction Id: {confirmedTransaction.Id}");
        Console.WriteLine($"IsAlreadyInChain: {chain.IsAlreadyInChain(confirmedTransaction.Id)}");
        var replayRejected = false;
        try
        {
            chain.SubmitTransaction(confirmedTransaction);
            Console.WriteLine("Replay rejected: False (unexpected acceptance)");
        }
        catch (Exception ex)
        {
            replayRejected = true;
            Console.WriteLine($"Replay rejected: True - {ex.Message}");
        }

        Console.WriteLine();
        Console.WriteLine("--- 4. Chain replacement does not extend mempool lifetime ---");
        var reorgTime = DateTime.UtcNow;
        var reorgChain = new BlockChain(1, utcNow: () => reorgTime);
        if (!reorgChain.MinePending(alice.Address).success)
        {
            Console.WriteLine("Could not fund Alice for the replacement scenario.");
            return;
        }
        var queuedTransaction = transactionService.CreateTransaction(alice, bob.Address, 1);
        reorgChain.SubmitTransaction(queuedTransaction);
        Console.WriteLine($"Queued transaction {queuedTransaction.Id} at {reorgTime:O}");

        reorgTime = reorgTime.AddMinutes(1);
        var replacementChain = new BlockChain(1);
        if (!replacementChain.MinePending(alice.Address).success || !replacementChain.MinePending("ReplacementMiner").success)
        {
            Console.WriteLine("Could not build the replacement chain.");
            return;
        }
        var replaced = reorgChain.TryReplaceChain(replacementChain.Chain);
        var pendingAfterRebuild = reorgChain.GetMempoolSnapshot();
        Console.WriteLine($"Chain replaced at {reorgTime:O}: {replaced}, pending after rebuild: {pendingAfterRebuild.Count}");

        reorgTime = reorgTime.AddMinutes(1).AddSeconds(1);
        var afterRebuildExpiry = reorgChain.GetMempoolSnapshot();
        var lifetimeNotExtended = replaced && pendingAfterRebuild.Count == 1 && afterRebuildExpiry.Count == 0;
        Console.WriteLine($"Advanced demo clock to {reorgTime:O}");
        Console.WriteLine($"Pending after original 2-minute lifetime: {afterRebuildExpiry.Count}");
        Console.WriteLine($"Rebuild did not extend lifetime: {lifetimeNotExtended}");

        var allPassed = fourthRejected && expiredRemoved && replayRejected && lifetimeNotExtended;
        Console.WriteLine();
        Console.WriteLine($"Mempool limits demo: {(allPassed ? "PASS" : "FAIL")}");
        Console.WriteLine("========== END MEMPOOL LIMITS DEMO ==========");
    }

    private static void RunHalvingDemo()
    {
        Console.WriteLine("========== HALVING DEMO ==========");
        var demoChain = new BlockChain(1);

        var nextIndex = demoChain.GetChainSnapshot().Last().Index + 1;
        Console.WriteLine($"Current reward for block #{nextIndex}: {demoChain.GetCurrentReward().ToString(CultureInfo.InvariantCulture)}");

        for (int i = 0; i < 11; i++)
        {
            var result = demoChain.MinePending("HalvingDemoMiner");
            if (!result.success || result.data == null)
            {
                Console.WriteLine("Could not mine the demo block.");
                return;
            }

            var block = result.data;
            var reward = block.Transactions.First(t => t.IsCoinbase).Amount;
            Console.WriteLine($"Block #{block.Index}: reward = {reward.ToString(CultureInfo.InvariantCulture)}");
        }

        nextIndex = demoChain.GetChainSnapshot().Last().Index + 1;
        Console.WriteLine($"Current reward for block #{nextIndex}: {demoChain.GetCurrentReward().ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"IsValid: {demoChain.IsValid()}");
        Console.WriteLine("========== END HALVING DEMO ==========");
    }

    private static void RunBlockchainSecurityDemo()
    {
        Console.WriteLine("========== BLOCKCHAIN SECURITY ==========");
        var demoChain = new BlockChain(2, 5);
        while (demoChain.Chain.Count < 8)
        {
            if (!demoChain.MinePending("DemoMiner").success)
            {
                Console.WriteLine("Could not build the demo chain.");
                return;
            }
        }

        Console.WriteLine($"Demo blocks: {demoChain.Chain.Count}");
        Console.WriteLine($"Chain valid before tampering: {demoChain.IsValid()}");
        Console.WriteLine();
        Console.WriteLine("--- Difficulty history ---");
        demoChain.PrintDifficultyHistory();

        const int tamperedIndex = 2;
        var tamperedBlock = demoChain.Chain[tamperedIndex];
        var oldData = string.IsNullOrEmpty(tamperedBlock.Data) ? "(empty)" : tamperedBlock.Data;

        Console.WriteLine();
        Console.WriteLine($"--- Change Data in block #{tamperedIndex} ---");
        Console.WriteLine($"Old Data: {oldData}");
        tamperedBlock.Data = "Tampered data: payment redirected to attacker";
        Console.WriteLine($"New Data: {tamperedBlock.Data}");
        PrintInvalidBlock(demoChain);
        Console.WriteLine($"IsValid: {demoChain.IsValid()}");

        Console.WriteLine();
        Console.WriteLine($"--- Recalculate only Hash of block #{tamperedIndex} ---");
        tamperedBlock.Hash = demoChain._hashingService.ComputeHashBlock(tamperedBlock);
        Console.WriteLine($"New Hash: {tamperedBlock.Hash}");
        Console.WriteLine($"DifficultyAtMining: {tamperedBlock.DifficultyAtMining}, Nonce: {tamperedBlock.Nonce}");
        PrintInvalidBlock(demoChain);
        Console.WriteLine($"IsValid: {demoChain.IsValid()}");

        Console.WriteLine();
        Console.WriteLine($"--- RepairChain({tamperedIndex}) ---");
        var repair = demoChain.RepairChain(tamperedIndex);
        PrintInvalidBlock(demoChain);
        Console.WriteLine($"IsValid: {demoChain.IsValid()}");
        Console.WriteLine($"Chain valid after repair: {repair.IsValid}");
    }

    private static Block CreateBenchmarkBlock(int difficulty)
    {
        return new Block
        {
            Index = 1,
            Author = "benchmark",
            Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Transactions = new List<Transaction>(),
            PreviousHash = new string('0', 64),
            MerkleRoot = new string('a', 64),
            DifficultyAtMining = difficulty,
            Nonce = 0
        };
    }

    private static async Task RunMiningBenchmarkAsync()
    {
        Console.WriteLine("Benchmark difficulty (1-6):");
        if (!int.TryParse(Console.ReadLine(), out var difficulty) || difficulty < 1 || difficulty > 6)
        {
            Console.WriteLine("Wrong difficulty. Enter a number from 1 to 6.");
            return;
        }

        Console.WriteLine("Repetitions (1-20):");
        if (!int.TryParse(Console.ReadLine(), out var repetitions) || repetitions < 1 || repetitions > 20)
        {
            Console.WriteLine("Wrong repetitions count. Enter a number from 1 to 20.");
            return;
        }

        var miningService = new MiningService();
        int workers = Environment.ProcessorCount;
        int warmupDifficulty = Math.Min(difficulty, 3);

        Console.WriteLine("Warming up...");
        miningService.MineBlockSequential(CreateBenchmarkBlock(warmupDifficulty), warmupDifficulty);
        await miningService.MineBlockParallelAsync(CreateBenchmarkBlock(warmupDifficulty), warmupDifficulty, workers);

        var baseBlock = CreateBenchmarkBlock(difficulty);
        var sequentialTimes = new double[repetitions];
        var parallelTimes = new double[repetitions];
        var stopwatch = new Stopwatch();

        for (int i = 0; i < repetitions; i++)
        {
            baseBlock.Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i);
            if (i % 2 == 0)
            {
                stopwatch.Restart();
                miningService.MineBlockSequential(baseBlock, difficulty);
                stopwatch.Stop();
                sequentialTimes[i] = stopwatch.Elapsed.TotalSeconds;

                stopwatch.Restart();
                await miningService.MineBlockParallelAsync(baseBlock, difficulty, workers);
                stopwatch.Stop();
                parallelTimes[i] = stopwatch.Elapsed.TotalSeconds;
            }
            else
            {
                stopwatch.Restart();
                await miningService.MineBlockParallelAsync(baseBlock, difficulty, workers);
                stopwatch.Stop();
                parallelTimes[i] = stopwatch.Elapsed.TotalSeconds;

                stopwatch.Restart();
                miningService.MineBlockSequential(baseBlock, difficulty);
                stopwatch.Stop();
                sequentialTimes[i] = stopwatch.Elapsed.TotalSeconds;
            }
        }

        double sequentialAverage = sequentialTimes.Average();
        double parallelAverage = parallelTimes.Average();
        double speedup = sequentialAverage / parallelAverage;

        Console.WriteLine("========== MINING BENCHMARK ==========");
        Console.WriteLine($"Difficulty: {difficulty}, repetitions: {repetitions}, worker threads: {workers}");
        Console.WriteLine("Sequential times (s): " + string.Join(", ", sequentialTimes.Select(t => t.ToString("F4", CultureInfo.InvariantCulture))));
        Console.WriteLine("Parallel times (s):   " + string.Join(", ", parallelTimes.Select(t => t.ToString("F4", CultureInfo.InvariantCulture))));
        Console.WriteLine($"Sequential average: {sequentialAverage.ToString("F4", CultureInfo.InvariantCulture)} s");
        Console.WriteLine($"Parallel average:   {parallelAverage.ToString("F4", CultureInfo.InvariantCulture)} s");
        Console.WriteLine($"Speedup: {speedup.ToString("F2", CultureInfo.InvariantCulture)}x");
        Console.WriteLine(speedup > 1
            ? $"Acceleration: {(speedup - 1) * 100:F1}%"
            : "No acceleration on this machine.");
        Console.WriteLine("======================================");
    }

    static async Task Main(string[] args)
    {
        if (args.Contains("--security-demo", StringComparer.OrdinalIgnoreCase))
        {
            RunWalletSecurityDemo();
            return;
        }

        if (args.Contains("--halving-demo", StringComparer.OrdinalIgnoreCase))
        {
            RunHalvingDemo();
            return;
        }

        if (args.Contains("--mempool-demo", StringComparer.OrdinalIgnoreCase))
        {
            RunMempoolLimitsDemo();
            return;
        }

        if (args.Contains("--audit", StringComparer.OrdinalIgnoreCase))
        {
            RunAudit();
            return;
        }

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
            Console.WriteLine("14. Compare mining performance");
            Console.WriteLine("15. Blockchain security");
            Console.WriteLine("16. Safe block creation");
            Console.WriteLine("17. Exit");
            Console.WriteLine("18. Wallet security");
            Console.WriteLine("19. Mempool limits");
        }

        Task? miningTask = null;
        CancellationTokenSource? activeMiningCts = null;

        async Task MineInBackgroundAsync(string minerAddress)
        {
            using var cts = new CancellationTokenSource();
            activeMiningCts = cts;

            try
            {
                var mined = await blockChain.MinePendingAsync(minerAddress, useParallel: true, cancellationToken: cts.Token);
                if (mined.success && mined.data != null)
                {
                    Console.WriteLine($"Block {mined.data.Index} added successfully in {mined.data.MiningDuration:F4} s.");
                    await p2pService.BroadcastBlock(mined.data);
                }
                else
                {
                    Console.WriteLine(mined.message);
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Mining cancelled.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Block not added: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(activeMiningCts, cts))
                    activeMiningCts = null;
            }
        }

        PrintMenu();
        var enter = Console.ReadLine();

        
        while (enter != "17")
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

                        var confirmedBalance = balanceService.GetBalance(activeWallet.Address, blockChain.GetChainSnapshot());
                        var spent = blockChain.GetMempoolSnapshot().Where(t => t.From == activeWallet.Address).Sum(t => t.Amount);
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
                        if (miningTask is { IsCompleted: false })
                        {
                            Console.WriteLine("Mining is already in progress.");
                            break;
                        }

                        Console.WriteLine($"Mining block for {activeWallet.Name} in the background...");
                        miningTask = MineInBackgroundAsync(activeWallet.Address);
                        Console.WriteLine("The menu remains available while mining.");
                        break;
                    }
                case "3":
                    displayService.DisplayBlockChain(blockChain);
                    break;
                case "4":
                    Console.WriteLine($"Is valid: {blockChain.IsChainValid(blockChain.GetChainSnapshot())}");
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
                        var confirmed = balanceService.GetBalance(activeWallet.Address, blockChain.GetChainSnapshot());
                        var pendingOut = blockChain.GetMempoolSnapshot().Where(t => t.From == activeWallet.Address).Sum(t => t.Amount);
                        Console.WriteLine($"Wallet: {activeWallet.Name}");
                        Console.WriteLine($"Confirmed balance: {confirmed}");
                        Console.WriteLine($"Available balance: {confirmed - pendingOut}");
                        break;
                    }
                case "8":
                    displayService.DisplayMempool(blockChain.GetMempoolSnapshot());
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
                        var chainSnapshot = blockChain.GetChainSnapshot();
                        var mempoolSnapshot = blockChain.GetMempoolSnapshot();
                        foreach (var historyBlock in chainSnapshot)
                        {
                            foreach (var tx in historyBlock.Transactions)
                            {
                                if (tx.From != myAddress && tx.To != myAddress) continue;
                                anyTransactions = true;
                                var sign = tx.To == myAddress ? "+" : "-";
                                Console.WriteLine($"[block {historyBlock.Index}] {sign}{tx.Amount} | {tx.From} -> {tx.To}");
                            }
                        }
                        foreach (var tx in mempoolSnapshot)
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
                        var chainSnapshot = blockChain.GetChainSnapshot();
                        var lastBlock = chainSnapshot.Last();
                        Console.WriteLine($"Blocks: {chainSnapshot.Count}");
                        Console.WriteLine($"Last block: #{lastBlock.Index} {lastBlock.Hash}");
                        Console.WriteLine($"Difficulty: {blockChain.Difficulty}");
                        Console.WriteLine($"Current reward: {blockChain.GetCurrentReward().ToString(CultureInfo.InvariantCulture)}");
                        Console.WriteLine($"Pending transactions: {blockChain.GetMempoolSnapshot().Count}");
                        Console.WriteLine($"Peers: {p2pService.GetPeers().Count}");
                        Console.WriteLine($"Chain valid: {blockChain.IsChainValid(chainSnapshot)}");
                        break;
                    }
                case "14":
                    {
                        if (miningTask is { IsCompleted: false })
                        {
                            Console.WriteLine("Mining is in progress. Wait for it to finish before running the comparison.");
                            break;
                        }

                        await RunMiningBenchmarkAsync();
                        break;
                    }
                case "15":
                    RunBlockchainSecurityDemo();
                    break;
                case "16":
                    RunSafeBlockCreationDemo();
                    break;
                case "18":
                    RunWalletSecurityDemo(allowLookup: true);
                    break;
                case "19":
                    RunMempoolLimitsDemo();
                    break;
                default:
                    Console.WriteLine("Invalid option. Please try again.");
                    break;
            }
            
            PrintMenu();
            enter = Console.ReadLine();
        }

        if (miningTask != null)
        {
            activeMiningCts?.Cancel();
            await miningTask;
        }
    }
}
