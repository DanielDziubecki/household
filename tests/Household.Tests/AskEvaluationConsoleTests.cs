using Xunit;

namespace Household.Tests;

[CollectionDefinition(nameof(AskEvaluationConsoleTests), DisableParallelization = true)]
public sealed class IsolatedEvaluationConsole;

[Collection(nameof(AskEvaluationConsoleTests))]
public sealed class AskEvaluationConsoleTests
{
    [Fact]
    public async Task UnexpectedFailureLeaksNeitherConsoleStreamNorExceptionDetails()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var exit = await AskEvaluation.RunConsoleAsync(_ =>
            {
                Console.WriteLine("invented prompt on stdout");
                Console.Error.WriteLine("invented response on stderr");
                throw new HttpRequestException("invented upstream diagnostics");
            });

            Assert.NotEqual(0, exit);
            Assert.Equal("evaluation-failed" + Environment.NewLine, stdout.ToString() + stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}
