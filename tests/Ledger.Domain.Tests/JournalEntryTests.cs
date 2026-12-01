namespace Ledger.Domain.Tests;

public class JournalEntryTests
{
    private static readonly Guid A = Guid.CreateVersion7();
    private static readonly Guid B = Guid.CreateVersion7();
    private static readonly Guid C = Guid.CreateVersion7();

    private static JournalEntry Create(params PostingLine[] lines) =>
        JournalEntry.Create("Test entry", TestData.Eur, lines, TestData.Now);

    private static void ShouldBeRejected(string expectedCode, params PostingLine[] lines) =>
        Should.Throw<DomainException>(() => Create(lines)).Code.ShouldBe(expectedCode);

    [Fact]
    public void A_balanced_entry_is_created_with_numbered_lines()
    {
        var entry = Create(PostingLine.Debit(A, 1_000), PostingLine.Credit(B, 600), PostingLine.Credit(C, 400));

        entry.Id.Version.ShouldBe(7);
        entry.Description.ShouldBe("Test entry");
        entry.Currency.ShouldBe(TestData.Eur);
        entry.PostedAt.ShouldBe(TestData.Now);
        entry.ReversalOfEntryId.ShouldBeNull();
        entry.TotalAmount.ShouldBe(1_000);
        entry.Lines.Select(l => (l.LineNumber, l.AccountId, l.Direction, l.Amount)).ShouldBe(
        [
            (1, A, EntryDirection.Debit, 1_000L),
            (2, B, EntryDirection.Credit, 600L),
            (3, C, EntryDirection.Credit, 400L),
        ]);
        entry.Lines.ShouldAllBe(l => l.EntryId == entry.Id);
    }

    [Fact]
    public void Unbalanced_entries_are_rejected() =>
        ShouldBeRejected(DomainErrors.UnbalancedEntry, PostingLine.Debit(A, 1_000), PostingLine.Credit(B, 999));

    [Fact]
    public void Entries_with_only_debits_are_rejected() =>
        ShouldBeRejected(DomainErrors.UnbalancedEntry, PostingLine.Debit(A, 100), PostingLine.Debit(B, 100));

    [Fact]
    public void Entries_with_fewer_than_two_lines_are_rejected()
    {
        ShouldBeRejected(DomainErrors.TooFewLines);
        ShouldBeRejected(DomainErrors.TooFewLines, PostingLine.Debit(A, 100));
    }

    [Fact]
    public void Entries_with_more_than_the_maximum_number_of_lines_are_rejected()
    {
        var lines = Enumerable.Range(0, JournalEntry.MaxLines + 1)
            .Select(i => i == 0
                ? PostingLine.Credit(Guid.CreateVersion7(), JournalEntry.MaxLines)
                : PostingLine.Debit(Guid.CreateVersion7(), 1))
            .ToArray();

        ShouldBeRejected(DomainErrors.TooManyLines, lines);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-100L)]
    [InlineData(Money.MaxAmount + 1)]
    public void Lines_with_invalid_amounts_are_rejected(long amount) =>
        // Debit and credit carry the same amount so that only the amount rule can fail.
        ShouldBeRejected(DomainErrors.InvalidAmount, PostingLine.Debit(A, amount), PostingLine.Credit(B, amount));

    [Fact]
    public void The_same_account_cannot_appear_twice() =>
        ShouldBeRejected(DomainErrors.DuplicateAccountInEntry, PostingLine.Debit(A, 100), PostingLine.Credit(A, 100));

    [Fact]
    public void Undefined_directions_are_rejected() =>
        ShouldBeRejected(DomainErrors.InvalidDirection, new PostingLine(A, (EntryDirection)0, 100), PostingLine.Credit(B, 100));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_descriptions_are_rejected(string? description) =>
        Should.Throw<DomainException>(() =>
                JournalEntry.Create(description!, TestData.Eur, [PostingLine.Debit(A, 1), PostingLine.Credit(B, 1)], TestData.Now))
            .Code.ShouldBe(DomainErrors.InvalidDescription);

    [Fact]
    public void Too_long_descriptions_are_rejected() =>
        Should.Throw<DomainException>(() =>
                JournalEntry.Create(
                    new string('x', JournalEntry.MaxDescriptionLength + 1),
                    TestData.Eur,
                    [PostingLine.Debit(A, 1), PostingLine.Credit(B, 1)],
                    TestData.Now))
            .Code.ShouldBe(DomainErrors.InvalidDescription);

    [Fact]
    public void Posted_at_is_normalised_to_utc()
    {
        var local = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(3));

        var entry = JournalEntry.Create("x", TestData.Eur, [PostingLine.Debit(A, 1), PostingLine.Credit(B, 1)], local);

        entry.PostedAt.Offset.ShouldBe(TimeSpan.Zero);
        entry.PostedAt.ShouldBe(local);
    }

    [Fact]
    public void The_entry_does_not_share_state_with_the_input_or_expose_a_mutable_list()
    {
        var input = new List<PostingLine> { PostingLine.Debit(A, 100), PostingLine.Credit(B, 100) };
        var entry = JournalEntry.Create("x", TestData.Eur, input, TestData.Now);

        input.Add(PostingLine.Credit(C, 50));

        entry.Lines.Count.ShouldBe(2);
        (entry.Lines as List<JournalLine>).ShouldBeNull();
    }

    [Fact]
    public void A_reversal_swaps_every_direction_and_references_the_original()
    {
        var original = Create(PostingLine.Debit(A, 1_000), PostingLine.Credit(B, 600), PostingLine.Credit(C, 400));
        var later = TestData.Now.AddHours(1);

        var reversal = original.CreateReversal(later);

        reversal.Id.ShouldNotBe(original.Id);
        reversal.ReversalOfEntryId.ShouldBe(original.Id);
        reversal.Currency.ShouldBe(original.Currency);
        reversal.PostedAt.ShouldBe(later);
        reversal.Description.ShouldBe($"Reversal of {original.Id}");
        reversal.Lines.Select(l => (l.AccountId, l.Direction, l.Amount)).ShouldBe(
        [
            (A, EntryDirection.Credit, 1_000L),
            (B, EntryDirection.Debit, 600L),
            (C, EntryDirection.Debit, 400L),
        ]);
    }

    [Fact]
    public void A_reversal_can_carry_a_custom_description() =>
        Create(PostingLine.Debit(A, 1), PostingLine.Credit(B, 1))
            .CreateReversal(TestData.Now, "Customer refund")
            .Description.ShouldBe("Customer refund");

    [Fact]
    public void A_reversal_cannot_be_reversed()
    {
        var reversal = Create(PostingLine.Debit(A, 1), PostingLine.Credit(B, 1)).CreateReversal(TestData.Now);

        Should.Throw<DomainException>(() => reversal.CreateReversal(TestData.Now))
            .Code.ShouldBe(DomainErrors.CannotReverseReversal);
    }
}
