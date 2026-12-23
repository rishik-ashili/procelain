using Porcelain.Core;
using Porcelain.Engine;

namespace Porcelain.Tests;

public class ModelStartTests
{
    [Theory]
    [InlineData(true, 0, -1)]   // the card holds everything
    [InlineData(true, 1, 18)]   // half of it
    [InlineData(true, 2, 0)]    // the processor
    [InlineData(false, 0, 0)]   // the card is turned off
    public async Task TheFirstChoiceThatWorksIsUsed(bool card, int failures, int layers)
    {
        var failed = new List<Fit>();
        var fit = await Fit.FirstAsync(card, f => failed.Count < failures ? throw new InsufficientMemoryException() : Task.CompletedTask, (f, _) => failed.Add(f));
        Assert.Equal(layers, fit!.Value.Layers);
        Assert.Equal(failures, failed.Count);
    }

    [Fact]
    public async Task ItGivesUpAfterTheSmallestChoice()
    {
        int tries = 0;
        Assert.Null(await Fit.FirstAsync(true, _ => { tries++; throw new InsufficientMemoryException(); }, (_, _) => { }));
        Assert.Equal(Fit.Choices(true).Count, tries);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Fit.FirstAsync(true, _ => throw new OperationCanceledException(), (_, _) => { }));
        await Assert.ThrowsAsync<ModelIssue>(() => Fit.FirstAsync(true, _ => throw new DllNotFoundException(), (_, _) => throw new ModelIssue("No runtime.")));
    }

    [Fact]
    public void AModelThatDoesNotFitIsNotMistakenForAMissingEngine()
    {
        Assert.False(LocalModel.EngineMissing(new LLama.Exceptions.LoadWeightsFailedException("model.gguf")));
        Assert.False(LocalModel.EngineMissing(new InsufficientMemoryException()));
        // A full graphics card, as reported from a real PC.
        Assert.False(LocalModel.EngineMissing(new LLama.Exceptions.RuntimeError("failed to initialize the context: failed to allocate compute pp buffers")));
        Assert.True(LocalModel.EngineMissing(new TypeInitializationException("NativeApi", new LLama.Exceptions.RuntimeError("The native library cannot be correctly loaded."))));
    }

    [Fact]
    public void ACrashLeavesAMarkAndANormalEndDoesNot()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var mark = new CardMark(path);
        Assert.False(mark.WasLeft);
        var first = mark.Set();
        var second = mark.Set();
        first.Dispose(); first.Dispose();
        Assert.True(new CardMark(path).WasLeft);
        second.Dispose();
        Assert.False(new CardMark(path).WasLeft);
        mark.Set();
        mark.Clear();
        Assert.False(new CardMark(path).WasLeft);
    }
}
