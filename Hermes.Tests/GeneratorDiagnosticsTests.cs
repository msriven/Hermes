using System.IO;
using Hermes.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Hermes.Tests;

public class GeneratorDiagnosticsTests
{
    [Fact]
    public void ReportsIncompatibleCanExecuteAndInvalidPropertyPathAtAttribute()
    {
        var compilation = Compile("""
            using System;
            using System.ComponentModel;
            using Hermes;

            partial class ViewModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Value => 1;
                private bool CanRun(string text) => true;

                [Command(CanExecute = nameof(CanRun), ObservedProperties = new[] { "Value", "Value.Missing" })]
                private void Run(int? value) { }
            }
            """);

        var driver = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);
        Assert.Contains(diagnostics, d => d.Id == "HRM004" && d.Location.IsInSource);
        Assert.Contains(diagnostics, d => d.Id == "HRM008" && d.Location.IsInSource);
        Assert.DoesNotContain(updated.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var source = Assert.Single(driver.GetRunResult().GeneratedTrees).ToString();
        Assert.Contains("ObservesProperty(() => this.Value)", source);
        Assert.DoesNotContain("Value.Missing", source);
    }

    [Fact]
    public void ReportsCollisionsBetweenCommandsAndGeneratedCancelMembers()
    {
        var compilation = Compile("""
            using Hermes;
            using System.Threading.Tasks;

            partial class ViewModel
            {
                [Command(IncludeCancelCommand = true)]
                private Task SaveAsync() => Task.CompletedTask;

                [Command(Name = "CancelSaveCommand")]
                private void Stop() { }

                [Command(Name = "bad name")]
                private void Invalid() { }
            }
            """);

        var results = CreateDriver().RunGenerators(compilation).GetRunResult();
        Assert.Equal(2, results.Diagnostics.Count(d => d.Id == "HRM007" && d.Location.IsInSource));
        Assert.Contains(results.Diagnostics, d => d.Id == "HRM009");
        Assert.Empty(results.GeneratedTrees);
    }

    [Fact]
    public void UnrelatedCommandSourceRemainsCachedWhenOtherViewModelChanges()
    {
        var first = CSharpSyntaxTree.ParseText("""
            using Hermes;
            partial class First { [Command] void Save() {} }
            """);
        var second = CSharpSyntaxTree.ParseText("""
            using Hermes;
            partial class Second { [Command] void Load() {} }
            """);
        var compilation = Compile(first, second);
        var driver = CreateDriver().RunGenerators(compilation);
        var previous = Assert.Single(driver.GetRunResult().GeneratedTrees, t => t.ToString().Contains("LoadCommand"));
        var changed = first.WithChangedText(Microsoft.CodeAnalysis.Text.SourceText.From(
            first.ToString().Replace("void Save()", "void Close()")));
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(first, changed));

        var result = Assert.Single(driver.GetRunResult().Results);
        var current = Assert.Single(result.GeneratedSources, t => t.SourceText.ToString().Contains("LoadCommand"));
        Assert.Equal(previous.GetText().ToString(), current.SourceText.ToString());
        Assert.Contains(result.TrackedSteps["CommandSources"].SelectMany(step => step.Outputs), output =>
            output.Value is ValueTuple<string, string> source && source.Item2.Contains("LoadCommand")
            && output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged);
    }

    [Fact]
    public async Task ValueTaskSupportsTypedArgumentCanExecuteAndCancelProperty()
    {
        var vm = new ValueTaskViewModel();
        Assert.Same(vm.RefreshCommand.CancelCommand, vm.CancelRefreshCommand);
        Assert.False(vm.RefreshCommand.CanExecute(-1));
        await vm.RefreshCommand.ExecuteAsync(3);
        Assert.Equal(3, vm.Result);
    }

    private static GeneratorDriver CreateDriver()
        => CSharpGeneratorDriver.Create(
            [new CommandGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

    private static CSharpCompilation Compile(string source) => Compile(CSharpSyntaxTree.ParseText(source));

    private static CSharpCompilation Compile(params SyntaxTree[] trees)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(CommandAttribute).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path));
        return CSharpCompilation.Create("GeneratorInput", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }
}

public partial class ValueTaskViewModel
{
    public int Result { get; private set; }

    [Command(IncludeCancelCommand = true, CanExecute = nameof(CanRefresh))]
    private async ValueTask RefreshAsync(int value, CancellationToken token)
    {
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        Result = value;
    }

    private bool CanRefresh(long value) => value > 0;
}
