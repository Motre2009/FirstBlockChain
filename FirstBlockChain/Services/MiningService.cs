using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;
using FirstBlockChain.Models;

namespace FirstBlockChain.Services;

public class MiningService
{
    private readonly HashingService _hashingService;

    public MiningService()
    {
        _hashingService = new HashingService();
    }

    public void MineBlock(Block block, int difficulty)
    {
        string target = new string('0', difficulty);
        block.DifficultyAtMining = difficulty;
        block.Attempts = 0;
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            block.Attempts++;
            block.Hash = _hashingService.ComputeHashBlock(block);
            if (block.Hash.Substring(0, difficulty) == target)
            {
                stopwatch.Stop();
                block.MiningDuration = stopwatch.Elapsed.TotalSeconds;
                Console.WriteLine($"Hash found for block {block.Index}: {block.Hash}: {block.MiningDuration} seconds");
                break;
            }
            if (block.Nonce % 100000 == 0) 
            { 
                Console.WriteLine($"Mining block {block.Index}: Nonce={block.Nonce}, Hash={block.Hash}"); 
            }
            block.Nonce++;
        }
    }

    public Block MineBlockSequential(Block block, int difficulty, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        ValidateDifficulty(difficulty);
        return MineSequentialCore(CloneBlock(block), difficulty, cancellationToken);
    }

    public Task<Block> MineBlockAsync(Block block, int difficulty, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        ValidateDifficulty(difficulty);

        return Task.Run(() => MineSequentialCore(CloneBlock(block), difficulty, cancellationToken), cancellationToken);
    }

    public async Task<Block> MineBlockParallelAsync(Block block, int difficulty, int? workerCount = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        ValidateDifficulty(difficulty);

        int workers = workerCount ?? Environment.ProcessorCount;
        if (workers <= 0)
            throw new ArgumentOutOfRangeException(nameof(workerCount));

        cancellationToken.ThrowIfCancellationRequested();

        string target = new string('0', difficulty);
        int startNonce = block.Nonce;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Block? winner = null;
        long totalAttempts = 0;
        var stopwatch = Stopwatch.StartNew();
        var tasks = new Task[workers];

        for (int i = 0; i < workers; i++)
        {
            int workerIndex = i;
            tasks[i] = Task.Factory.StartNew(() =>
            {
                var candidate = CloneBlock(block);
                candidate.DifficultyAtMining = difficulty;
                candidate.Attempts = 0;
                long workerAttempts = 0;

                try
                {
                    for (long nonce = (long)startNonce + workerIndex; nonce <= int.MaxValue; nonce += workers)
                    {
                        if (linkedCts.IsCancellationRequested)
                            return;

                        workerAttempts++;
                        candidate.Nonce = (int)nonce;
                        candidate.Hash = _hashingService.ComputeHashBlock(candidate);

                        if (candidate.Hash.StartsWith(target, StringComparison.Ordinal))
                        {
                            if (Interlocked.CompareExchange(ref winner, candidate, null) == null)
                                linkedCts.Cancel();
                            return;
                        }
                    }
                }
                finally
                {
                    Interlocked.Add(ref totalAttempts, workerAttempts);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            linkedCts.Cancel();
            throw;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (winner == null)
        {
            if (linkedCts.IsCancellationRequested)
                throw new OperationCanceledException("Mining was cancelled.", linkedCts.Token);

            throw new InvalidOperationException("No valid nonce was found in the nonce range.");
        }

        stopwatch.Stop();
        winner.MiningDuration = stopwatch.Elapsed.TotalSeconds;
        winner.Attempts = totalAttempts;
        return winner;
    }

    private Block MineSequentialCore(Block candidate, int difficulty, CancellationToken cancellationToken)
    {
        string target = new string('0', difficulty);
        candidate.DifficultyAtMining = difficulty;
        candidate.Attempts = 0;
        var stopwatch = Stopwatch.StartNew();

        for (long nonce = candidate.Nonce; nonce <= int.MaxValue; nonce++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            candidate.Attempts++;
            candidate.Nonce = (int)nonce;
            candidate.Hash = _hashingService.ComputeHashBlock(candidate);

            if (candidate.Hash.StartsWith(target, StringComparison.Ordinal))
            {
                stopwatch.Stop();
                candidate.MiningDuration = stopwatch.Elapsed.TotalSeconds;
                return candidate;
            }
        }

        throw new InvalidOperationException("No valid nonce was found in the nonce range.");
    }

    private static Block CloneBlock(Block source)
    {
        return new Block
        {
            Index = source.Index,
            Author = source.Author,
            Timestamp = source.Timestamp,
            Transactions = new List<Transaction>(source.Transactions ?? new List<Transaction>()),
            Data = source.Data,
            Hash = source.Hash,
            DifficultyAtMining = source.DifficultyAtMining,
            PreviousHash = source.PreviousHash,
            Nonce = source.Nonce,
            MerkleRoot = source.MerkleRoot,
            MiningDuration = source.MiningDuration,
            Attempts = source.Attempts
        };
    }

    private static void ValidateDifficulty(int difficulty)
    {
        if (difficulty < 0)
            throw new ArgumentOutOfRangeException(nameof(difficulty));
    }
}
