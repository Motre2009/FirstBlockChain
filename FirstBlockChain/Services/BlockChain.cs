using FirstBlockChain.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Text.Json;

namespace FirstBlockChain.Services;

public class BlockChain
{
    public List<Block> Chain { get; set; }
    public readonly HashingService _hashingService;
    private readonly MiningService _miningService;
    private readonly TransactionService _transactionService;
    private readonly BalanceService _balanceService;
    private readonly Func<DateTime> _utcNow;
    public Mempool Mempool { get; private set; }

    public string FilePath { get; set; }
    public int Difficulty { get; set; }
    public readonly double _targetBlockTime = 5;
    public readonly int _adjustmentInterval = 3;
    private readonly int _maxDifficulty;
    public int MaxTransactionsPerBlock { get; private set; } = 6;
    private const decimal InitialMinerReward = 30m;
    private const int HalvingInterval = 5;
    private CancellationTokenSource? _activeMiningCts;

    public BlockChain(int difficulty, int maxDifficulty = int.MaxValue, Func<DateTime>? utcNow = null)
    {
        _miningService = new MiningService();
        _hashingService = new HashingService();
        _transactionService = new TransactionService();
        _balanceService = new BalanceService();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Mempool = new Mempool(_utcNow);
        Chain = new List<Block>();
        Difficulty = difficulty;
        _maxDifficulty = Math.Max(1, maxDifficulty);
        CreateGenesisBlock();
    }

    public decimal GetCurrentReward()
    {
        lock (this)
        {
            return GetRewardForBlock(Chain[^1].Index + 1);
        }
    }

    public decimal GetRewardForBlock(int index)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "Block index cannot be negative.");
        if (index == 0)
            return 0;

        int halvings = (index - 1) / HalvingInterval;
        decimal reward = InitialMinerReward;
        for (int i = 0; i < halvings && reward > 0; i++)
            reward /= 2;

        return reward;
    }

    public void SaveToFile()
    {
        if (string.IsNullOrWhiteSpace(FilePath)) return;
        try
        {
            var json = JsonSerializer.Serialize(Chain);
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Could not save blockchain: {ex.Message}");
        }
    }

    public bool LoadFromFile()
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath)) return false;
        try
        {
            var json = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<List<Block>>(json);

            if (loaded == null || loaded.Count == 0) return false;
            if (loaded[0].Hash != Chain[0].Hash) return false;
            if (!IsChainValid(loaded)) return false;

            Chain = loaded;
            Difficulty = Chain.Last().DifficultyAtMining;
            if (Chain.Last().Index % _adjustmentInterval == 0)
                AdjustDifficulty();

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void CreateGenesisBlock()
    {
        var genesisBlock = new Block
        {
            Index = 0,
            Author = "System",
            Transactions = new List<Transaction>(),
            PreviousHash = "0",
            Timestamp = DateTime.Parse("01.01.2023 00:00:00")
        };
        genesisBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(genesisBlock.Transactions);
        _miningService.MineBlock(genesisBlock, Difficulty);
        Chain.Add(genesisBlock);
    }

    public (Block data, bool success) MinePending(string minerAddress)
    {
        lock (this)
        {
            var batchTransactions = Mempool.Peek(MaxTransactionsPerBlock - 1);
            var result = AddBlock(batchTransactions, minerAddress);
            return (result.block!, result.success);
        }
    }

    public (bool success, string reason, Block? block) AddBlock(List<Transaction> transactions, string minerAddress)
    {
        lock (this)
        {
            if (transactions == null)
                return (false, "Transaction list cannot be null.", null);

            var transactionCopy = new List<Transaction>(transactions);
            var validation = ValidateUserTransactions(transactionCopy, Chain);
            if (!validation.isValid)
                return (false, validation.reason, null);

            if (string.IsNullOrWhiteSpace(minerAddress))
                return (false, "Miner address is required.", null);

            var previousBlock = Chain[Chain.Count - 1];
            int nextBlockIndex = previousBlock.Index + 1;
            var coinbaseTransaction = Transaction.CreateCoinbaseTransaction(minerAddress, GetRewardForBlock(nextBlockIndex));
            transactionCopy.Insert(0, coinbaseTransaction);

            var newBlock = new Block
            {
                Index = nextBlockIndex,
                Author = minerAddress,
                Transactions = transactionCopy,
                PreviousHash = previousBlock.Hash,
                Timestamp = DateTime.UtcNow
            };

            newBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(newBlock.Transactions);
            _activeMiningCts?.Cancel();
            _miningService.MineBlock(newBlock, Difficulty);

            var minedValidation = ValidateBlockTransactionsDetailed(newBlock, Chain);
            if (!minedValidation.isValid)
                return (false, minedValidation.reason, null);

            Chain.Add(newBlock);
            Mempool.RemoveTransactions(transactionCopy.Skip(1).ToList());

            if (newBlock.Index % _adjustmentInterval == 0)
            {
                AdjustDifficulty();
            }

            SaveToFile();
            return (true, string.Empty, newBlock);
        }
    }

    public async Task<(Block? data, bool success, string message)> MinePendingAsync(string minerAddress, bool useParallel = false, CancellationToken cancellationToken = default)
    {
        Block newBlock;
        Block startingTip;
        int startingCount;
        int difficulty;
        List<Transaction> batchTransactions;
        CancellationTokenSource miningCts;

        lock (this)
        {
            if (_activeMiningCts != null)
                return (null, false, "Mining is already in progress.");

            var batchTransactionsSnapshot = Mempool.Peek(MaxTransactionsPerBlock - 1);
            batchTransactions = new List<Transaction>(batchTransactionsSnapshot);

            startingTip = Chain[Chain.Count - 1];
            startingCount = Chain.Count;
            difficulty = Difficulty;
            var coinbaseTransaction = Transaction.CreateCoinbaseTransaction(minerAddress, GetRewardForBlock(startingTip.Index + 1));
            var transactionCopy = new List<Transaction>(batchTransactions);
            transactionCopy.Insert(0, coinbaseTransaction);

            newBlock = new Block
            {
                Index = startingTip.Index + 1,
                Author = minerAddress,
                Transactions = transactionCopy,
                PreviousHash = startingTip.Hash,
                Timestamp = DateTime.UtcNow
            };

            var blockValidation = ValidateBlockTransactionsDetailed(newBlock, Chain);
            if (!blockValidation.isValid)
                return (null, false, blockValidation.reason);

            newBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(newBlock.Transactions);
            miningCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeMiningCts = miningCts;
        }

        try
        {
            Block mined;
            try
            {
                mined = useParallel
                    ? await _miningService.MineBlockParallelAsync(newBlock, difficulty, cancellationToken: miningCts.Token)
                    : await _miningService.MineBlockAsync(newBlock, difficulty, miningCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (null, false, "Mining cancelled because the blockchain changed.");
            }

            lock (this)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (Chain.Count != startingCount || !ReferenceEquals(Chain[Chain.Count - 1], startingTip))
                    return (null, false, "Blockchain changed during mining; the result was discarded.");

                var minedValidation = ValidateBlockTransactionsDetailed(mined, Chain);
                if (mined.Index != startingTip.Index + 1 ||
                    mined.PreviousHash != startingTip.Hash ||
                    mined.DifficultyAtMining != difficulty ||
                    !minedValidation.isValid)
                {
                    return (null, false, "Mined block is not valid for the current blockchain.");
                }

                Chain.Add(mined);
                Mempool.RemoveTransactions(batchTransactions);

                if (mined.Index % _adjustmentInterval == 0)
                    AdjustDifficulty();

                SaveToFile();
            }

            return (mined, true, string.Empty);
        }
        finally
        {
            lock (this)
            {
                if (ReferenceEquals(_activeMiningCts, miningCts))
                    _activeMiningCts = null;
            }
            miningCts.Dispose();
        }
    }

    public List<Block> GetChainSnapshot()
    {
        lock (this)
        {
            return new List<Block>(Chain);
        }
    }

    public List<Transaction> GetMempoolSnapshot()
    {
        lock (this)
        {
            return Mempool.transactionsPending.ToList();
        }
    }

    public bool TryAddBlock(Block block)
    {
        lock (this)
        {
            if (block == null || block.DifficultyAtMining != Difficulty) return false;

            var candidate = new List<Block>(Chain) { block };
            if (!IsChainValid(candidate)) return false;

            Chain.Add(block);
            Mempool.RemoveTransactions(block.Transactions);
            _activeMiningCts?.Cancel();

            if (block.Index % _adjustmentInterval == 0)
                AdjustDifficulty();

            SaveToFile();
            return true;
        }
    }

    public bool IsAlreadyInChain(string txId)
    {
        if (string.IsNullOrWhiteSpace(txId))
            return false;

        lock (this)
        {
            return Chain.Any(block => block.Transactions != null &&
                block.Transactions.Any(tx => tx != null && string.Equals(tx.Id, txId, StringComparison.Ordinal)));
        }
    }

    public void SubmitTransaction(Transaction transaction)
    {
        lock (this)
        {
            SubmitTransactionInternal(transaction, null);
        }
    }

    private void SubmitTransactionInternal(Transaction transaction, DateTime? receivedAt)
    {
        if (transaction == null)
            throw new ArgumentNullException(nameof(transaction));
        if (string.IsNullOrWhiteSpace(transaction.Id))
            throw new ArgumentException("Transaction Id is required.");

        if (IsAlreadyInChain(transaction.Id))
            throw new ArgumentException($"Transaction '{transaction.Id}' is already confirmed in the blockchain.");

        if (transaction.IsCoinbase || transaction.From == "Coinbase")
            throw new ArgumentException("Coinbase transactions are not allowed in the mempool.");

        if (!_balanceService.HasSufficientBalance(transaction.From, transaction.Amount, Chain, Mempool.transactionsPending.ToList()))
        {
            var message = $"Insufficient balance for transaction: {transaction.ToRawString()}";
            Console.WriteLine(message);
            throw new ArgumentException(message);
        }

        var result = Mempool.AddTransactionToMempool(transaction, receivedAt);
        if (!result.isSuccess)
            throw new ArgumentException(result.message);
    }

    public void AddTransaction(Transaction transaction)
    {
        lock (this)
        {
            SubmitTransaction(transaction);
        }
    }

    private void AdjustDifficulty()
    {
        var recent = Chain.Where(b => b.Index > 0).TakeLast(_adjustmentInterval).ToList();
        if (recent.Count == 0) return;

        var avgMiningTime = recent.Average(b => b.MiningDuration);

        if (avgMiningTime < _targetBlockTime)
        {
            Difficulty = Math.Min(_maxDifficulty, Difficulty + 1);
            Console.WriteLine($"Difficulty increased to {Difficulty}");
        }
        else if (avgMiningTime > _targetBlockTime)
        {
            Difficulty = Math.Max(1, Difficulty - 1);
            Console.WriteLine($"Difficulty decreased to {Difficulty}");
        }
    }

    public bool TryReplaceChain(List<Block> newChain) 
    {
        lock (this)
        {
            if (newChain.Count <= Chain.Count) 
                return false;
            if (!IsChainValid(newChain)) 
                return false;
            if (newChain.Sum(c => c.DifficultyAtMining) < Chain.Sum(c => c.DifficultyAtMining))
                return false;
            var oldPending = Mempool.GetPendingWithReceivedAt();
            Chain = new List<Block>(newChain);
            Difficulty = Chain.Last().DifficultyAtMining;
            Mempool.RemoveTransactions(oldPending.Select(entry => entry.Transaction).ToList());
            _activeMiningCts?.Cancel();
            foreach (var entry in oldPending)
            {
                try
                {
                    SubmitTransactionInternal(entry.Transaction, entry.ReceivedAt);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Pending transaction '{entry.Transaction.Id}' was not kept after chain replacement: {ex.Message}");
                }
            }
            SaveToFile();
            return true;
        }
    }

    public bool IsValid()
    {
        lock (this)
        {
            return IsChainValid(Chain);
        }
    }

    public bool IsChainValid(List<Block> chain)
    {
        return FindFirstInvalidBlock(chain).reason == null;
    }

    public (Block? block, string? reason) FindFirstInvalidBlock()
    {
        lock (this)
        {
            return FindFirstInvalidBlock(Chain);
        }
    }

    private (Block? block, string? reason) FindFirstInvalidBlock(IReadOnlyList<Block>? chain)
    {
        if (chain == null || chain.Count == 0)
            return (null, "Chain is empty");

        for (int i = 0; i < chain.Count; i++)
        {
            var currentBlock = chain[i];
            if (currentBlock == null)
                return (null, $"Block at position {i} is null");

            if (currentBlock.Index != i)
                return (currentBlock, "Invalid block index");

            if (currentBlock.Hash != _hashingService.ComputeHashBlock(currentBlock))
                return (currentBlock, "Invalid hash");

            if (i == 0)
            {
                if (currentBlock.PreviousHash != "0")
                    return (currentBlock, "Invalid previous hash");
            }
            else if (currentBlock.PreviousHash != chain[i - 1].Hash)
            {
                return (currentBlock, "Invalid previous hash");
            }

            if (!MeetsProofOfWork(currentBlock))
                return (currentBlock, "Proof of Work does not meet DifficultyAtMining");

            var computedMerkleRoot = _hashingService.ComputeMerkleRoot(currentBlock.Transactions);
            if (currentBlock.MerkleRoot != computedMerkleRoot)
                return (currentBlock, "Invalid transactions");

            if (i == 0)
            {
                if (currentBlock.Transactions == null || currentBlock.Transactions.Count != 0)
                    return (currentBlock, "Invalid transactions");
            }
            else if (!ValidateBlockTransactions(currentBlock, chain.Take(i).ToList()))
            {
                return (currentBlock, "Invalid transactions");
            }
        }

        return (null, null);
    }

    private static bool MeetsProofOfWork(Block block)
    {
        if (block.DifficultyAtMining < 0 || block.DifficultyAtMining > 64 || string.IsNullOrEmpty(block.Hash))
            return false;

        var target = new string('0', block.DifficultyAtMining);
        return block.Hash.StartsWith(target, StringComparison.Ordinal);
    }

    public void PrintDifficultyHistory()
    {
        var snapshot = GetChainSnapshot();
        Console.WriteLine("Index | DifficultyAtMining | Attempts | MiningDuration");
        Console.WriteLine("------+--------------------+----------+---------------");

        foreach (var block in snapshot)
        {
            var duration = block.MiningDuration.ToString("F4", CultureInfo.InvariantCulture);
            Console.WriteLine($"{block.Index,5} | {block.DifficultyAtMining,18} | {block.Attempts,8} | {duration,13}");
        }
    }

    public (int ReminedBlocks, long TotalAttempts, double ElapsedSeconds, bool IsValid) RepairChain(int startIndex)
    {
        lock (this)
        {
            if (startIndex < 1)
                throw new ArgumentOutOfRangeException(nameof(startIndex), "The genesis block is not repaired.");
            if (startIndex >= Chain.Count)
                throw new ArgumentOutOfRangeException(nameof(startIndex), "Start index is outside the blockchain.");

            var prefix = Chain.Take(startIndex).ToList();
            if (!IsChainValid(prefix))
                throw new InvalidOperationException("Cannot repair the chain because an earlier block is invalid.");

            _activeMiningCts?.Cancel();

            var stopwatch = Stopwatch.StartNew();
            int reminedBlocks = 0;
            long totalAttempts = 0;

            for (int i = startIndex; i < Chain.Count; i++)
            {
                var block = Chain[i];
                if (block == null)
                    throw new InvalidOperationException($"Block at position {i} is null and cannot be repaired.");

                block.PreviousHash = Chain[i - 1].Hash;
                block.MerkleRoot = _hashingService.ComputeMerkleRoot(block.Transactions);
                block.Nonce = 0;
                _miningService.MineBlock(block, block.DifficultyAtMining);

                totalAttempts += block.Attempts;
                reminedBlocks++;
            }

            stopwatch.Stop();
            double elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
            bool isValid = IsChainValid(Chain);

            Console.WriteLine("Repair completed:");
            Console.WriteLine($"Remined blocks: {reminedBlocks}");
            Console.WriteLine($"Total attempts: {totalAttempts}");
            Console.WriteLine($"Elapsed time: {elapsedSeconds.ToString("F4", CultureInfo.InvariantCulture)} s");
            Console.WriteLine($"IsValid: {isValid}");

            return (reminedBlocks, totalAttempts, elapsedSeconds, isValid);
        }
    }

    public bool ValidateBlockTransactions(Block block, List<Block> chainHistory)
    {
        return ValidateBlockTransactionsDetailed(block, chainHistory).isValid;
    }

    private (bool isValid, string reason) ValidateBlockTransactionsDetailed(Block? block, List<Block>? chainHistory)
    {
        if (block == null)
            return (false, "Block cannot be null.");

        if (chainHistory == null)
            return (false, "Blockchain history cannot be null.");

        if (block.Index < 0)
            return (false, "Block index cannot be negative.");

        if (block.Transactions == null)
            return (false, "Block transactions cannot be null.");

        var transactions = block.Transactions;
        if (transactions.Count == 0)
            return (false, "Block must contain a coinbase reward transaction.");

        if (transactions.Count > MaxTransactionsPerBlock)
            return (false, $"Block can contain at most {MaxTransactionsPerBlock} transactions including the coinbase reward.");

        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < transactions.Count; i++)
        {
            var tx = transactions[i];
            if (tx == null)
                return (false, $"Transaction #{i + 1} in the block is null.");

            if (string.IsNullOrWhiteSpace(tx.Id))
                return (false, $"Transaction #{i + 1} in the block has an empty Id.");

            if (seenIds.TryGetValue(tx.Id, out var firstPosition))
            {
                return (false, $"Duplicate transaction Id '{tx.Id}' inside the block at positions {firstPosition} and {i + 1}.");
            }

            seenIds.Add(tx.Id, i + 1);
        }

        var rewardTransaction = transactions[0];
        if (!rewardTransaction.IsCoinbase ||
            rewardTransaction.Amount != GetRewardForBlock(block.Index) ||
            rewardTransaction.From != "Coinbase" ||
            string.IsNullOrWhiteSpace(rewardTransaction.To))
        {
            return (false, "Invalid coinbase reward transaction.");
        }

        var userTransactions = transactions.Skip(1).ToList();
        return ValidateUserTransactions(userTransactions, chainHistory);
    }

    private (bool isValid, string reason) ValidateUserTransactions(List<Transaction> transactions, List<Block> chainHistory)
    {
        if (transactions == null)
            return (false, "Transaction list cannot be null.");

        int maxUserTransactions = MaxTransactionsPerBlock - 1;
        if (transactions.Count > maxUserTransactions)
        {
            return (false, $"Block can contain at most {maxUserTransactions} user transactions plus the coinbase reward (MaxTransactionsPerBlock = {MaxTransactionsPerBlock}).");
        }

        var confirmedAtBlock = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var historicBlock in chainHistory)
        {
            if (historicBlock?.Transactions == null) continue;

            foreach (var confirmedTransaction in historicBlock.Transactions)
            {
                if (confirmedTransaction?.Id != null && !confirmedAtBlock.ContainsKey(confirmedTransaction.Id))
                    confirmedAtBlock[confirmedTransaction.Id] = historicBlock.Index;
            }
        }

        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var accepted = new List<Transaction>();

        for (int i = 0; i < transactions.Count; i++)
        {
            var tx = transactions[i];
            if (tx == null)
                return (false, $"Transaction #{i + 1} is null.");

            if (tx.IsCoinbase || tx.From == "Coinbase")
                return (false, $"Transaction #{i + 1} is a coinbase transaction and is not allowed in the transaction list.");

            if (string.IsNullOrWhiteSpace(tx.Id))
                return (false, $"Transaction #{i + 1} has an empty Id.");

            if (seenIds.TryGetValue(tx.Id, out var firstPosition))
            {
                return (false, $"Duplicate transaction Id '{tx.Id}' in the block at positions {firstPosition} and {i + 1}.");
            }

            if (confirmedAtBlock.TryGetValue(tx.Id, out var confirmedBlockIndex))
                return (false, $"Transaction Id '{tx.Id}' is already confirmed in block #{confirmedBlockIndex}.");

            (bool isValid, string errorMessage) validateResult;
            try
            {
                validateResult = _transactionService.ValidateTransaction(tx);
            }
            catch (Exception ex)
            {
                var error = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                return (false, $"Transaction #{i + 1} (Id '{tx.Id}') has invalid data: {error}.");
            }

            if (!validateResult.isValid)
                return (false, $"Transaction #{i + 1} (Id '{tx.Id}') is invalid: {validateResult.errorMessage}.");

            if (!_balanceService.HasSufficientBalance(tx.From, tx.Amount, chainHistory, accepted))
            {
                var available = _balanceService.GetBalance(tx.From, chainHistory)
                    - accepted.Where(t => t.From == tx.From).Sum(t => t.Amount);
                return (false, $"Insufficient balance for transaction #{i + 1} (Id '{tx.Id}'): {tx.From} has {available} available, but {tx.Amount} is required.");
            }

            seenIds.Add(tx.Id, i + 1);
            accepted.Add(tx);
        }

        return (true, string.Empty);
    }
}
