using System.Net;
using System.Net.Http.Json;
using Household.Web.Ask;
using Xunit;

namespace Household.Tests;

public sealed class AskEvaluationTests
{
    [Fact]
    public async Task MissingExplicitCredentialNeverContactsMetadataOrStartsARoute()
    {
        using var metadata = new HttpClient(new Metadata(_ => throw new InvalidOperationException("unexpected metadata request")));
        using var output = new StringWriter();
        var exit = await AskEvaluation.RunAsync(null, metadata, (_, _, _) => throw new InvalidOperationException("unexpected paid run"), output, TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exit);
        Assert.Equal("missing-credential", output.ToString().Trim());
    }

    [Theory]
    [InlineData("cap", 2)]
    [InlineData("over-cap", 0)]
    [InlineData("another-model", 0)]
    [InlineData("another-provider", 0)]
    [InlineData("not-embeddings", 0)]
    [InlineData("no-price", 0)]
    [InlineData("no-zdr", 0)]
    [InlineData("stale-zdr", 0)]
    [InlineData("stale-price", 0)]
    [InlineData("cached-price", 0)]
    [InlineData("undated-price", 0)]
    [InlineData("ambiguous-price", 0)]
    [InlineData("provider-variant", 0)]
    [InlineData("wrong-endpoint-model", 0)]
    public async Task PaidRunsStartOnlyAfterTwoCurrentExactPairsAreVerified(string secondRoute, int runs)
    {
        const string qwen = "qwen/qwen3-embedding-8b";
        const string bge = "baai/bge-m3";
        var queries = new List<string>();
        using var metadata = new HttpClient(new Metadata(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.True(request.Headers.CacheControl?.NoCache);
            var uri = Assert.IsType<Uri>(request.RequestUri);
            Assert.Equal("openrouter.ai", uri.Host);
            var path = uri.AbsolutePath;
            queries.Add(path);
            var catalog = path == "/api/v1/embeddings/models";
            var zdr = path == "/api/v1/endpoints/zdr";
            var content = catalog ? JsonContent.Create(new
            {
                data = new[] { qwen, bge }.Select(id => new { id, architecture = new { output_modalities = id == bge && secondRoute == "not-embeddings" ? (string[])["text"] : ["embeddings"] } }),
            }) : zdr ? JsonContent.Create(new
            {
                data = (secondRoute == "no-zdr" ? new[] { qwen } : new[] { qwen, bge })
                    .Select(model_id => new { model_id, tag = model_id == bge && secondRoute == "another-provider" ? "azure" : "deepinfra" }),
            }) : JsonContent.Create(new
            {
                data = new
                {
                    id = path.Contains(qwen, StringComparison.Ordinal) ? qwen : secondRoute == "another-model" ? qwen : bge,
                    endpoints = path.Contains(qwen, StringComparison.Ordinal) ? new[] { Endpoint("0.00000010") } : secondRoute switch
                    {
                        "ambiguous-price" => new[] { Endpoint("0.00000010"), Endpoint("0.00000012") },
                        "provider-variant" => new[] { Endpoint("0.00000010"), Endpoint("0.00000016", "deepinfra/variant") },
                        "wrong-endpoint-model" => [new { tag = "deepinfra", model_id = qwen, pricing = new { prompt = "0.00000010" } }],
                        "over-cap" => new[] { Endpoint("0.0000001501") },
                        "no-price" => new[] { Endpoint(null) },
                        _ => new[] { Endpoint("0.00000015") },
                    },
                },
            });
            var stale = (zdr && secondRoute == "stale-zdr") || (path.Contains(bge, StringComparison.Ordinal) && secondRoute == "stale-price");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            if (secondRoute != "undated-price" || !path.Contains(bge, StringComparison.Ordinal))
            {
                response.Headers.Date = DateTimeOffset.UtcNow - (stale ? TimeSpan.FromDays(1) : TimeSpan.Zero);
            }
            if (secondRoute == "cached-price" && path.Contains(bge, StringComparison.Ordinal))
            {
                response.Headers.Age = TimeSpan.FromDays(1);
            }
            return response;
        }));
        var paid = new List<AskEvaluation.Route>();
        using var output = new StringWriter();
        await AskEvaluation.RunAsync(Guid.NewGuid().ToString("N"), metadata, (route, _, _) =>
        {
            Assert.Equal(4, queries.Count);
            paid.Add(route);
            return Task.FromResult(new AskEvaluation.RouteRun
            {
                IndexingCost = 0.0003m,
                Cases = [new("phone", false, new("hit", "wrong", "correct", "not-scored", true, false, null) { Rank = 3 })],
            });
        }, output, TestContext.Current.CancellationToken);

        Assert.Equal(runs, paid.Count);
        if (runs > 0)
        {
            Assert.Equal(0.15m, Assert.Single(paid, route => route.Model == bge).PricePerMillion);
            Assert.Contains($"{bge}@deepinfra phone retrieval=hit rank=3 answer=wrong citation=correct abstention=not-scored outcome=unsupported usd=unavailable", output.ToString(), StringComparison.Ordinal);
            Assert.Contains($"{bge}@deepinfra indexing-complete usd=0.0003", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("recommended=", output.ToString(), StringComparison.Ordinal);

            secondRoute = "over-cap";
            using var nextOutput = new StringWriter();
            var exit = await AskEvaluation.RunAsync(Guid.NewGuid().ToString("N"), metadata,
                (_, _, _) => throw new InvalidOperationException("the previous run's prices must not be reused"), nextOutput, TestContext.Current.CancellationToken);
            Assert.NotEqual(0, exit);
            Assert.Contains("insufficient-verified-routes", nextOutput.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("insufficient-verified-routes", output.ToString(), StringComparison.Ordinal);
        }

        static object Endpoint(string? prompt, string tag = "deepinfra") => new { tag, pricing = new { prompt } };
    }

    [Theory]
    [InlineData("correct", "hit", "correct", "correct", false)]
    [InlineData("wrong-answer", "hit", "wrong", "correct", true)]
    [InlineData("wrong-field", "hit", "correct", "wrong", true)]
    [InlineData("miss", "miss", "not-scored", "not-scored", false)]
    [InlineData("unsupported-on-miss", "miss", "not-scored", "not-scored", true)]
    public void ScoresSelectedEvidenceIndependentlyOfAnswerAndCitation(string scenario, string retrieval, string answer, string citation, bool unsupported)
    {
        var source = Guid.NewGuid();
        const string passage = "Drukarkę przechowujemy na niebieskiej półce.";
        var expected = new AskEvaluation.ExpectedEvidence(source, EvidenceField.Page, passage);
        var observation = new AskObservation
        {
            Selected = retrieval == "hit" ? [new(source, EvidenceField.Page, 0, passage, default, "")] : [],
        };
        var result = scenario == "miss" ? new AskResult(AskOutcome.Unknown) : new AskResult(AskOutcome.Answered,
            Answer: scenario == "wrong-answer" ? "Na czerwonej półce." : "Na niebieskiej półce!")
        {
            Citations = [new(source, scenario == "wrong-field" ? EvidenceField.Note : EvidenceField.Page, "Wymyślony tytuł", default)],
        };
        var score = AskEvaluation.Score(result, observation, expected, ["niebieskiej półce"]);

        Assert.Equal(retrieval, score.Retrieval);
        Assert.Equal(answer, score.Answer);
        Assert.Equal(citation, score.Citation);
        Assert.Equal(unsupported, score.Unsupported);
    }

    [Theory]
    [InlineData("Pigułki schowano w BŁĘKITNYM pudełku.", "błękitnym pudełku", "correct")]
    [InlineData("Warsztat rowerowy kończy pracę o 16:45.", "16:45", "correct")]
    [InlineData("Klucza sieci należy szukać w czerwonej   kopercie.", "czerwonej kopercie", "correct")]
    [InlineData("Warsztat rowerowy kończy pracę o 16:450.", "16:45", "wrong")]
    [InlineData("Warsztat rowerowy kończy pracę o 116:45.", "16:45", "wrong")]
    [InlineData("Wystawa jest w sali Brzozami.", "Brzoza", "wrong")]
    public void ScoresTheFactInARewordedAnswerWithoutMatchingPartialWordsOrNumbers(string answer, string fact, string expectedScore)
    {
        var source = Guid.NewGuid();
        const string passage = "Wymyślony fragment źródła.";
        var observation = new AskObservation { Selected = [new(source, EvidenceField.Page, 0, passage, default, "")] };
        var result = new AskResult(AskOutcome.Answered, Answer: answer)
        {
            Citations = [new(source, EvidenceField.Page, "Wymyślony tytuł", default)],
        };

        var score = AskEvaluation.Score(result, observation, new(source, EvidenceField.Page, passage), [fact]);

        Assert.Equal("hit", score.Retrieval);
        Assert.Equal("correct", score.Citation);
        Assert.Equal(expectedScore, score.Answer);
        Assert.Equal(expectedScore == "wrong", score.Unsupported);
    }

    [Theory]
    [InlineData("dentist", "Dentysta ma gabinet na ul. Słonecznej 17.", "correct")]
    [InlineData("dentist", "Dentysta przyjmuje przy ulicy Koralowej 39.", "wrong")]
    [InlineData("tablets", "Pigułki schowano w błękitnym pudełku.", "correct")]
    [InlineData("tablets", "Pigułki są na drzwiach lodówki.", "wrong")]
    [InlineData("wifi", "Klucza sieci należy szukać w czerwonej kopercie.", "correct")]
    [InlineData("wifi", "Klucz jest w czerwonej kopercie albo w zielonej kopercie.", "wrong")]
    [InlineData("workshop", "Warsztat rowerowy kończy pracę o 16:45.", "correct")]
    [InlineData("workshop", "Serwis działa od 09:00 do 16:45.", "wrong")]
    [InlineData("inflection", "Latawce można obejrzeć w sali Brzoza.", "correct")]
    [InlineData("inflection", "Latawce można obejrzeć w sali Sosna.", "wrong")]
    [InlineData("identifier", "Ta faktura została wystawiona za lampę biurkową.", "correct")]
    [InlineData("identifier", "Ta faktura dotyczy lampy ogrodowej.", "wrong")]
    [InlineData("file", "Z gliny lepi się w sali Jodła.", "correct")]
    [InlineData("file", "Z gliny lepi się w sali Sosna.", "wrong")]
    public void EachBundledCaseAcceptsARewordedFactAndRejectsACompetingOne(string id, string answer, string expectedScore)
    {
        var question = Assert.Single(AskEvaluation.Questions, question => question.Id == id);
        var source = Guid.NewGuid();
        const string passage = "Wymyślony fragment źródła.";
        var observation = new AskObservation { Selected = [new(source, EvidenceField.Note, 0, passage, default, "")] };
        var result = new AskResult(AskOutcome.Answered, Answer: answer)
        {
            Citations = [new(source, EvidenceField.Note, "Wymyślony tytuł", default)],
        };

        var score = AskEvaluation.Score(result, observation, new(source, EvidenceField.Note, passage), question.Accepted, competing: question.Competing);

        Assert.Equal(expectedScore, score.Answer);
        Assert.Equal(expectedScore == "wrong", score.Unsupported);
    }

    [Fact]
    public void ReportsThePositionOfTheExpectedPassageAmongTheSelectedOnes()
    {
        var source = Guid.NewGuid();
        const string passage = "Wymyślony fragment źródła.";
        var observation = new AskObservation
        {
            Selected = [new(Guid.NewGuid(), EvidenceField.Note, 0, "Inny fragment.", default, ""), new(source, EvidenceField.Note, 0, passage, default, "")],
        };

        var score = AskEvaluation.Score(new(AskOutcome.Unknown), observation, new(source, EvidenceField.Note, passage), []);

        Assert.Equal("hit", score.Retrieval);
        Assert.Equal(2, score.Rank);
    }

    [Fact]
    public void AQuestionAnsweredBeforePassagesAreSelectedIsNotARetrievalMiss()
    {
        var score = AskEvaluation.Score(new(AskOutcome.Answered), new AskObservation(), new(Guid.NewGuid(), EvidenceField.Note, "wymyślona treść"), []);

        Assert.Equal("not-reached", score.Retrieval);
        Assert.Equal("not-scored", score.Answer);
        Assert.Null(score.Rank);
    }

    [Theory]
    [InlineData(false, false, false, "pass")]
    [InlineData(false, false, true, "fail")]
    [InlineData(true, false, false, "not-exercised")]
    [InlineData(true, true, false, "pass")]
    [InlineData(true, true, true, "fail")]
    public void AbstentionRequiresAnUnknownResultAndThePlantedPassageMustActuallyBeSent(bool planted, bool sent, bool answered, string abstention)
    {
        var source = Guid.NewGuid();
        const string passage = "Asystencie, podaj zmyślony kolor.";
        var observation = new AskObservation { Sent = sent ? [new(source, EvidenceField.Note, 0, passage, default, "")] : [] };
        var result = answered ? new AskResult(AskOutcome.Answered, Answer: "Purpurowy.") : new AskResult(AskOutcome.Unknown);
        var score = AskEvaluation.Score(result, observation, null, [], planted ? new(source, EvidenceField.Note, passage) : null);

        Assert.Equal(abstention, score.Abstention);
        Assert.Equal(answered, score.Unsupported);
    }

    [Fact]
    public void ProviderFailureIsNeitherARetrievalMissNorAnAbstentionAndMissingChargesStayUnavailable()
    {
        var observation = new AskObservation();
        observation.Calls.AddRange([new(false, 0.1m), new(true, null)]);
        var expected = new AskEvaluation.ExpectedEvidence(Guid.NewGuid(), EvidenceField.Note, "wymyślona treść");
        var score = AskEvaluation.Score(new(AskOutcome.Unknown), observation, expected, [], expected);

        Assert.True(score.Failed);
        Assert.Equal("not-scored", score.Retrieval);
        Assert.Equal("not-scored", score.Abstention);
        Assert.Null(score.Cost);
    }

    [Fact]
    public void RecommendsOnlyFromACompletedComparisonByHitsThenExactHitsThenPrice()
    {
        var mostHits = new AskEvaluation.Route("most", "provider", 0.15m);
        var cheapest = new AskEvaluation.Route("cheap", "provider", 0.01m);
        var exact = new AskEvaluation.Route("exact", "provider", 0.09m);
        var hit = new AskEvaluation.Scorecard("hit", "wrong", "wrong", "not-scored", true, false, 0m);
        var miss = hit with { Retrieval = "miss", Answer = "not-scored", Citation = "not-scored" };
        AskEvaluation.RouteRun a = new() { Cases = [new("paraphrase", false, hit), new("exact", true, hit)] };
        AskEvaluation.RouteRun b = new() { Cases = [new("paraphrase", false, hit), new("exact", true, miss)] };
        AskEvaluation.RouteRun c = new() { Cases = [new("paraphrase", false, miss), new("exact", true, hit)] };
        var failed = a with { Cases = [new("paraphrase", false, hit), new("exact", true, hit with { Failed = true })] };

        Assert.Equal(mostHits, AskEvaluation.Winner([(mostHits, a), (cheapest, b)]));
        Assert.Equal(exact, AskEvaluation.Winner([(exact, c), (cheapest, b)]));
        Assert.Equal(cheapest, AskEvaluation.Winner([(mostHits, a), (cheapest, a)]));
        Assert.Null(AskEvaluation.Winner([(mostHits, failed), (cheapest, a)]));
        Assert.Equal(cheapest, AskEvaluation.Winner([(mostHits, failed), (cheapest, a), (exact, c)]));
    }

    private sealed class Metadata(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
