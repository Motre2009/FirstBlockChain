using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Security.Cryptography;
using FirstBlockChain.Models;

namespace FirstBlockChain.Services;

public class HashingService
{

    public string ComputeHash(string input)
    {
        using (var sha256 = SHA256.Create())
        {
            byte[] inputBytes = Encoding.UTF8.GetBytes(input);
            byte[] hashBytes = sha256.ComputeHash(inputBytes);
            return BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
        }
    }

    public string ComputeHashBlock(Block block) 
    {
        string blockData = $"{block.Index}{block.Author}{block.Timestamp:O}{block.MerkleRoot}{block.PreviousHash}{block.Nonce}{block.Data}{block.DifficultyAtMining}";
        return ComputeHash(blockData);
    }

    public string ComputeMerkleRoot(List<Transaction> transactions) 
    {
        if (transactions == null || transactions.Count == 0)
        {
            return string.Empty;
        }
    
        var hashes = transactions.Select(t => ComputeHash(t.ToRawString())).ToList();

        while (hashes.Count > 1) 
        {
            var newHashes = new List<string>();
            for (int i = 0; i < hashes.Count; i += 2)
            {
                if (i + 1 < hashes.Count)
                {
                    var combinedHash = ComputeHash(hashes[i] + hashes[i + 1]);
                    newHashes.Add(combinedHash);
                }
                else
                {
                    newHashes.Add(hashes[i]);

                }
            }
            hashes = newHashes;
        }
        return hashes[0];
    }
}
