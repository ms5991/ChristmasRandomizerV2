using System.Numerics;
using ChristmasRandomizerV2.Core;
using Xunit;

namespace ChristmasRandomizerV2.Algorithm.Tests;

public class MappingManagerTests
{
    private static HashSet<Person> People(int count) =>
        Enumerable.Range(0, count).Select(i => new Person(((char)('A' + i)).ToString(), null)).ToHashSet();

    private static MappingManager Manager() => new(null, _ => BigInteger.Zero);

    private static void AssertValid(Mapping mapping, ISet<Person> people, Restrictions restrictions)
    {
        Assert.Equal(people.Count, mapping.NumMappings);
        Assert.Equal(people.Count, mapping.Select(p => p.Key).Distinct().Count());
        Assert.Equal(people.Count, mapping.Select(p => p.Value).Distinct().Count());
        foreach (var pair in mapping)
        {
            Assert.Contains(pair.Key, people);
            Assert.Contains(pair.Value, people);
            Assert.NotEqual(pair.Key, pair.Value);
            if (restrictions.InvalidMappings.TryGetValue(pair.Key, out var excluded))
                Assert.DoesNotContain(pair.Value, excluded);
        }
        foreach (var pair in restrictions.RequiredMappings)
            Assert.Equal(pair.Value, mapping.Get(pair.Key));
    }

    [Fact]
    public void EmptyIsValidAndSingleParticipantIsImpossible()
    {
        var empty = People(0);
        Assert.Equal(0, Manager().Generate(empty, new Restrictions(empty)).NumMappings);
        Assert.Equal(BigInteger.One, Manager().CountCompletions(empty, new Restrictions(empty)));
        var single = People(1);
        Assert.Throws<InvalidOperationException>(() => Manager().Generate(single, new Restrictions(single)));
    }

    [Fact]
    public void CompletionCountIsReportedOnceBeforeAnyRandomSelection()
    {
        var people = People(4);
        var restrictions = new Restrictions(people);
        int reports = 0;
        var manager = new MappingManager(null, _ =>
        {
            Assert.Equal(1, reports);
            return BigInteger.Zero;
        });

        var mapping = manager.Generate(people, restrictions, total =>
        {
            Assert.Equal(0, reports++);
            Assert.Equal(new BigInteger(9), total);
        });

        Assert.Equal(1, reports);
        AssertValid(mapping, people, restrictions);
    }

    [Fact]
    public void ImpossibleAssignmentsReportZeroWithoutRandomSelection()
    {
        var people = People(1);
        int reports = 0;
        bool selected = false;
        var manager = new MappingManager(null, _ =>
        {
            selected = true;
            return BigInteger.Zero;
        });

        Assert.Throws<InvalidOperationException>(() =>
            manager.Generate(people, new Restrictions(people), total =>
            {
                reports++;
                Assert.Equal(BigInteger.Zero, total);
            }));

        Assert.Equal(1, reports);
        Assert.False(selected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RequiredAssignmentsAreRetainedAndRemovedFromResidualGraph(bool allRequired)
    {
        var people = People(4);
        var p = people.ToArray();
        var restrictions = new Restrictions(people);
        restrictions.Require(p[0], p[1]);
        restrictions.Require(p[1], p[2]);
        if (allRequired)
        {
            restrictions.Require(p[2], p[3]);
            restrictions.Require(p[3], p[0]);
        }
        AssertValid(Manager().Generate(people, restrictions), people, restrictions);
        Assert.Equal(BigInteger.One, Manager().CountCompletions(people, restrictions));
    }

    [Fact]
    public void HallViolationThrowsEvenWhenEveryGiverHasAnOption()
    {
        var people = People(4);
        var p = people.ToArray();
        var restrictions = new Restrictions(people);
        foreach (var giver in p.Take(2))
            foreach (var recipient in p.Where(r => !r.Equals(p[2])))
                restrictions.Restrict(giver, recipient);
        Assert.Equal(BigInteger.Zero, Manager().CountCompletions(people, restrictions));
        Assert.Throws<InvalidOperationException>(() => Manager().Generate(people, restrictions));
    }

    [Fact]
    public void FeasibleGreedyTrapSkipsDeadBranchWithoutRetries()
    {
        var people = People(3);
        var p = people.ToArray();
        var restrictions = new Restrictions(people);
        restrictions.Restrict(p[1], p[2]);
        // A->B would strand C. The unique completion is A->C, B->A, C->B.
        var manager = new MappingManager(null, maxIterations: 0);
        var mapping = manager.Generate(people, restrictions);
        AssertValid(mapping, people, restrictions);
        Assert.Equal(p[2], mapping.Get(p[0]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void MutatedRestrictionCollectionsAreValidated(int mutation)
    {
        var people = People(3);
        var p = people.ToArray();
        var unknown = new Person("Unknown", null);
        var restrictions = new Restrictions(people);
        switch (mutation)
        {
            case 0: restrictions.RequiredMappings[p[0]] = unknown; break;
            case 1: restrictions.RequiredMappings[unknown] = p[0]; break;
            case 2: restrictions.RequiredMappings[p[0]] = p[0]; break;
            case 3:
                restrictions.RequiredMappings[p[0]] = p[2];
                restrictions.RequiredMappings[p[1]] = p[2];
                break;
            case 4:
                restrictions.RequiredMappings[p[0]] = p[1];
                restrictions.InvalidMappings[p[0]].Add(p[1]);
                break;
            case 5: restrictions.InvalidMappings[p[0]].Add(unknown); break;
            case 6: restrictions.InvalidMappings[p[0]] = null; break;
            case 7: restrictions.InvalidMappings[unknown] = new HashSet<Person>(); break;
            case 8: restrictions.RequiredMappings[p[0]] = null; break;
        }
        Assert.Throws<InvalidOperationException>(() => Manager().Generate(people, restrictions));
    }

    [Fact]
    public void RestrictionMethodsRejectInvalidEdges()
    {
        var people = People(3);
        var p = people.ToArray();
        var restrictions = new Restrictions(people);
        Assert.Throws<InvalidOperationException>(() => restrictions.Require(p[0], p[0]));
        Assert.Throws<InvalidOperationException>(() => restrictions.Require(new Person("Unknown", null), p[0]));
        Assert.Throws<InvalidOperationException>(() => restrictions.Restrict(p[0], new Person("Unknown", null)));
        restrictions.Require(p[0], p[1]);
        Assert.Throws<InvalidOperationException>(() => restrictions.Require(p[2], p[1]));
        Assert.Throws<InvalidOperationException>(() => restrictions.Restrict(p[0], p[1]));
        restrictions.Restrict(p[1], p[2]);
        Assert.Throws<InvalidOperationException>(() => restrictions.Require(p[1], p[2]));
    }

    [Fact]
    public void RemovedExclusionEntryMeansNoExclusionsAndAliasesUseCanonicalPeople()
    {
        var people = People(3);
        var p = people.ToArray();
        var restrictions = new Restrictions(people);
        restrictions.InvalidMappings.Remove(p[1]);
        restrictions.RequiredMappings[new Person("a", "alias")] = new Person("b", "alias");
        var mapping = Manager().Generate(people, restrictions);
        AssertValid(mapping, people, restrictions);
        Assert.Same(p[1], mapping.Get(p[0]));
        Assert.All(mapping, pair => Assert.Same(people.Single(p => p.Equals(pair.Key)), pair.Key));
    }

    [Fact]
    public void ResidualLimitAppliesAfterRequirements()
    {
        var people = People(21);
        var restrictions = new Restrictions(people);
        var error = Assert.Throws<InvalidOperationException>(() => Manager().Generate(people, restrictions));
        Assert.Contains("20", error.Message);
        var p = people.ToArray();
        for (int i = 0; i < p.Length - 2; i++)
            restrictions.Require(p[i], p[(i + 1) % p.Length]);
        AssertValid(Manager().Generate(people, restrictions), people, restrictions);
    }

    [Fact]
    public void TwentyResidualParticipantsAreSupportedWithExactLargeCounts()
    {
        var people = People(20);
        var restrictions = new Restrictions(people);
        // Independent derangement recurrence: D(n) = (n - 1) * (D(n - 1) + D(n - 2)).
        BigInteger previous = BigInteger.One;
        BigInteger current = BigInteger.Zero;
        for (int n = 2; n <= people.Count; n++)
            (previous, current) = (current, (n - 1) * (current + previous));
        Assert.Equal(current, Manager().CountCompletions(people, restrictions));
        AssertValid(Manager().Generate(people, restrictions,
            total => Assert.Equal(current, total)), people, restrictions);
    }

    [Fact]
    public void CountsMatchBruteForceForEveryFourPersonExclusionGraph()
    {
        var people = People(4);
        var p = people.ToArray();
        var edges = (from giver in p
                     from recipient in p
                     where !giver.Equals(recipient)
                     select (giver, recipient)).ToArray();
        for (int mask = 0; mask < 1 << edges.Length; mask++)
        {
            var restrictions = new Restrictions(people);
            for (int i = 0; i < edges.Length; i++)
                if ((mask & (1 << i)) != 0)
                    restrictions.Restrict(edges[i].giver, edges[i].recipient);
            Assert.Equal(new BigInteger(BruteCount(p, restrictions)), Manager().CountCompletions(people, restrictions));
        }
    }

    private static int BruteCount(Person[] people, Restrictions restrictions)
    {
        var used = new HashSet<Person>();
        int Visit(int index)
        {
            if (index == people.Length) return 1;
            int count = 0;
            foreach (var recipient in people)
            {
                if (recipient.Equals(people[index]) || used.Contains(recipient) ||
                    restrictions.InvalidMappings[people[index]].Contains(recipient) ||
                    (restrictions.RequiredMappings.TryGetValue(people[index], out var required) && !required.Equals(recipient)))
                    continue;
                used.Add(recipient);
                count += Visit(index + 1);
                used.Remove(recipient);
            }
            return count;
        }
        return Visit(0);
    }

    private sealed class NeedDraw : Exception
    {
        internal readonly int Bound;
        internal NeedDraw(BigInteger bound) => Bound = (int)bound;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExhaustiveDrawPathsGiveEveryCompletionExactlyEqualProbability(bool required)
    {
        var people = People(4);
        var p = people.ToArray();
        var restrictions = new Restrictions(people);
        if (required) restrictions.Require(p[0], p[1]);
        var probabilities = new Dictionary<string, (BigInteger numerator, BigInteger denominator)>();
        var script = new List<int>();
        void Explore()
        {
            int position = 0;
            BigInteger denominator = BigInteger.One;
            var manager = new MappingManager(null, bound =>
            {
                if (position == script.Count) throw new NeedDraw(bound);
                denominator *= bound;
                return script[position++];
            });
            try
            {
                var result = manager.Generate(people, restrictions);
                AssertValid(result, people, restrictions);
                string key = string.Join(",", result.OrderBy(pair => pair.Key.Name).Select(pair => pair.Value.Name));
                var old = probabilities.GetValueOrDefault(key, (BigInteger.Zero, BigInteger.One));
                probabilities[key] = (old.Item1 * denominator + old.Item2, old.Item2 * denominator);
            }
            catch (NeedDraw next)
            {
                for (int ticket = 0; ticket < next.Bound; ticket++)
                {
                    script.Add(ticket);
                    Explore();
                    script.RemoveAt(script.Count - 1);
                }
            }
        }
        Explore();
        int total = BruteCount(p, restrictions);
        Assert.Equal(total, probabilities.Count);
        foreach (var probability in probabilities.Values)
            Assert.Equal(probability.denominator, probability.numerator * total);
    }

    [Fact]
    public void OrderingDoesNotDependOnSetInsertionOrder()
    {
        var people = People(4);
        var reversed = people.Reverse().ToHashSet();
        var first = Manager().Generate(people, new Restrictions(people)).ToArray();
        var second = Manager().Generate(reversed, new Restrictions(reversed)).ToArray();
        Assert.Equal(first, second);
    }

    [Fact]
    public void CryptographicSamplerProducesValidAssignmentsAndRejectsInvalidInjectedDraws()
    {
        var people = People(6);
        var restrictions = new Restrictions(people);
        AssertValid(new MappingManager(null).Generate(people, restrictions), people, restrictions);
        Assert.Throws<InvalidOperationException>(() =>
            new MappingManager(null, bound => bound).Generate(people, restrictions));
        Assert.Throws<InvalidOperationException>(() =>
            new MappingManager(null, _ => -BigInteger.One).Generate(people, restrictions));
    }

    [Fact]
    public void PersonIdentityIsImmutableCaseInsensitiveAndRejectsBlankNames()
    {
        var first = new Person("Alice", "first");
        var alias = new Person("ALICE", "second");
        Assert.Equal(first, alias);
        Assert.Equal(first.GetHashCode(), alias.GetHashCode());
        Assert.Single(new HashSet<Person> { first, alias });
        Assert.True(new Dictionary<Person, int> { [first] = 1 }.ContainsKey(alias));
        Assert.False(typeof(Person).GetProperty(nameof(Person.Name)).CanWrite);
        Assert.False(typeof(Person).GetProperty(nameof(Person.EmailAddress)).CanWrite);
        foreach (var name in new[] { null, "", " \t" })
            Assert.Throws<ArgumentException>(() => new Person(name, null));
    }

    [Fact]
    public void MappingRejectsDuplicateGiversAndRecipientsWithoutChangingExistingEntries()
    {
        var p = People(3).ToArray();
        var mapping = new Mapping();
        mapping.Add(p[0], p[1]);
        Assert.Throws<InvalidOperationException>(() => mapping.Add(new Person("a", null), p[2]));
        Assert.Throws<InvalidOperationException>(() => mapping.Add(p[2], new Person("b", null)));
        Assert.Equal(1, mapping.NumMappings);
        Assert.Equal(p[1], mapping.Get(p[0]));
        mapping.Clear();
        mapping.Add(p[2], p[1]);
        Assert.Equal(1, mapping.NumMappings);
    }
}
