using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

[assembly: InternalsVisibleTo("ChristmasRandomizerV2.Algorithm.Tests")]

namespace ChristmasRandomizerV2.Core
{
    public class MappingManager
    {
        private readonly ILogger logger;
        private readonly Func<BigInteger, BigInteger> draw;

        /// <summary>
        /// Creates an exact uniform sampler. maxIterations is retained for compatibility
        /// and is no longer used: generation never retries a greedy assignment.
        /// </summary>
        public MappingManager(ILogger logger, int maxIterations = 20)
            : this(logger, DrawBelow)
        {
        }

        internal MappingManager(ILogger logger, Func<BigInteger, BigInteger> draw)
        {
            this.logger = logger;
            this.draw = draw ?? throw new ArgumentNullException(nameof(draw));
        }

        /// <summary>
        /// Returns a uniformly selected complete valid bijection. Empty input returns
        /// an empty mapping. Invalid restrictions, impossible assignments, or more
        /// than 20 participants without required assignments throw InvalidOperationException.
        /// </summary>
        public Mapping Generate(ISet<Person> people, Restrictions restrictions)
            => Generate(people, restrictions, null);

        /// <summary>
        /// Reports the exact number of valid assignments once, before any random
        /// selection, then samples using the same cached completion counts.
        /// Reports zero before throwing for impossible assignments.
        /// </summary>
        public Mapping Generate(ISet<Person> people, Restrictions restrictions,
            Action<BigInteger> reportCompletionCount)
        {
            var problem = new CompletionProblem(people, restrictions);
            BigInteger total = problem.Count(problem.FullMask);
            reportCompletionCount?.Invoke(total);
            if (total.IsZero)
                throw new InvalidOperationException("No complete valid gift assignment exists.");

            var result = new Mapping();
            foreach (var pair in problem.Required)
            {
                result.Add(pair.Key, pair.Value);
                logger?.Log($"Adding required mapping from [{pair.Key.Name}] to [{pair.Value.Name}]");
            }

            int remaining = problem.FullMask;
            for (int giver = 0; giver < problem.Givers.Length; giver++)
            {
                BigInteger ticket = draw(total);
                if (ticket < 0 || ticket >= total)
                    throw new InvalidOperationException("The random draw must be within the exclusive bound.");

                int options = problem.Allowed[giver] & remaining;
                while (options != 0)
                {
                    int bit = options & -options;
                    options ^= bit;
                    BigInteger weight = problem.Count(remaining ^ bit);
                    if (ticket >= weight)
                    {
                        ticket -= weight;
                        continue;
                    }

                    Person recipient = problem.Recipients[BitOperations.TrailingZeroCount((uint)bit)];
                    result.Add(problem.Givers[giver], recipient);
                    logger?.Log($"Assigning [{problem.Givers[giver].Name}] to [{recipient.Name}]");
                    remaining ^= bit;
                    total = weight;
                    break;
                }
            }

            return result;
        }

        // Shared with focused tests to verify the exact counting recurrence independently
        // of sampling; this does not add a public API.
        internal BigInteger CountCompletions(ISet<Person> people, Restrictions restrictions)
        {
            var problem = new CompletionProblem(people, restrictions);
            return problem.Count(problem.FullMask);
        }

        private static BigInteger DrawBelow(BigInteger bound)
        {
            if (bound <= 0)
                throw new ArgumentOutOfRangeException(nameof(bound));
            if (bound == BigInteger.One)
                return BigInteger.Zero;

            byte[] bytes = (bound - 1).ToByteArray(isUnsigned: true, isBigEndian: true);
            int mask = 255;
            while ((mask >> 1) >= bytes[0])
                mask >>= 1;

            BigInteger candidate;
            do
            {
                RandomNumberGenerator.Fill(bytes);
                bytes[0] &= (byte)mask;
                candidate = new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
            } while (candidate >= bound);
            return candidate;
        }

        private sealed class CompletionProblem
        {
            internal readonly Person[] Givers;
            internal readonly Person[] Recipients;
            internal readonly KeyValuePair<Person, Person>[] Required;
            internal readonly int[] Allowed;
            internal readonly int FullMask;
            private readonly BigInteger[] counts;
            private readonly bool[] counted;

            internal CompletionProblem(ISet<Person> people, Restrictions restrictions)
            {
                if (people == null) throw new ArgumentNullException(nameof(people));
                if (restrictions == null) throw new ArgumentNullException(nameof(restrictions));

                var members = new Dictionary<Person, Person>();
                foreach (Person person in people)
                {
                    if (person == null || !members.TryAdd(person, person))
                        throw new InvalidOperationException("Participants must be non-null and have unique case-insensitive names.");
                }

                Person Member(Person person)
                {
                    if (person == null || !members.TryGetValue(person, out Person member))
                        throw new InvalidOperationException("A restriction endpoint is not a participant.");
                    return member;
                }

                var excluded = new Dictionary<Person, HashSet<Person>>();
                foreach (var pair in restrictions.InvalidMappings)
                {
                    Person giver = Member(pair.Key);
                    if (pair.Value == null || excluded.ContainsKey(giver))
                        throw new InvalidOperationException("Invalid exclusion collection.");
                    excluded.Add(giver, new HashSet<Person>(pair.Value.Select(Member)));
                }

                var required = new Dictionary<Person, Person>();
                var usedRecipients = new HashSet<Person>();
                foreach (var pair in restrictions.RequiredMappings)
                {
                    Person giver = Member(pair.Key);
                    Person recipient = Member(pair.Value);
                    if (giver.Equals(recipient))
                        throw new InvalidOperationException("A participant cannot be required to give to themselves.");
                    if (!required.TryAdd(giver, recipient) || !usedRecipients.Add(recipient))
                        throw new InvalidOperationException("Required mappings must have unique givers and recipients.");
                    if (excluded.TryGetValue(giver, out var invalid) && invalid.Contains(recipient))
                        throw new InvalidOperationException("A required mapping is also excluded.");
                }

                Person[] ordered = members.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                Required = ordered.Where(required.ContainsKey)
                    .Select(p => new KeyValuePair<Person, Person>(p, required[p])).ToArray();
                Givers = ordered.Where(p => !required.ContainsKey(p)).ToArray();
                Recipients = ordered.Where(p => !usedRecipients.Contains(p)).ToArray();
                if (Givers.Length > 20)
                    throw new InvalidOperationException("Exact uniform generation supports at most 20 participants without required assignments.");

                Allowed = new int[Givers.Length];
                for (int i = 0; i < Givers.Length; i++)
                    for (int j = 0; j < Recipients.Length; j++)
                        if (!Givers[i].Equals(Recipients[j]) &&
                            (!excluded.TryGetValue(Givers[i], out var invalid) || !invalid.Contains(Recipients[j])))
                            Allowed[i] |= 1 << j;

                FullMask = (1 << Givers.Length) - 1;
                counts = new BigInteger[FullMask + 1];
                counted = new bool[FullMask + 1];
                counts[0] = BigInteger.One;
                counted[0] = true;
            }

            internal BigInteger Count(int remaining)
            {
                if (counted[remaining]) return counts[remaining];
                int giver = Givers.Length - BitOperations.PopCount((uint)remaining);
                int options = Allowed[giver] & remaining;
                BigInteger total = BigInteger.Zero;
                while (options != 0)
                {
                    int bit = options & -options;
                    options ^= bit;
                    total += Count(remaining ^ bit);
                }
                counted[remaining] = true;
                return counts[remaining] = total;
            }
        }
    }
}
