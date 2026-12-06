using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.UnitTests;

public class DataRegionTests
{
    [Theory]
    [InlineData("eu", "eu", false, false)]
    [InlineData("us", "eu", false, true)]
    [InlineData("us", "eu", true, false)]
    [InlineData(null, "eu", false, false)]
    public void A_project_in_another_region_is_misdirected(string? projectRegion, string currentRegion, bool anyRegion, bool expected) =>
        Assert.Equal(expected, RegionGuard.IsMisdirected(projectRegion, currentRegion, anyRegion));

    [Fact]
    public void The_query_api_421_body_names_the_region_and_its_hosts()
    {
        var host = new RegionHost
        {
            IngestUrl = "https://us.ingest.reapdeep.test",
            DashboardUrl = "https://us.app.reapdeep.test",
            RecommenderUrl = "https://us.recommend.reapdeep.test",
        };

        var body = RegionResponses.Body("us", host);

        Assert.Equal("project.wrong_region", body.Error.Code);
        Assert.Equal("us", body.Region);
        Assert.Equal("https://us.app.reapdeep.test", body.DashboardUrl);
        Assert.Equal("https://us.ingest.reapdeep.test", body.IngestUrl);
    }

    [Fact]
    public void The_ingestion_421_body_names_the_region_and_its_ingest_host()
    {
        var host = new RegionHost { IngestUrl = "https://us.ingest.reapdeep.test" };

        var body = ReapDeep.Ingestion.Infrastructure.RegionResponses.Body("us", host);

        Assert.Equal("ingestion.wrong_region", body.Code);
        Assert.Equal("us", body.Region);
        Assert.Equal("https://us.ingest.reapdeep.test", body.IngestUrl);
    }

    [Fact]
    public void The_recommender_421_body_names_the_region_and_its_recommender_host()
    {
        var host = new RegionHost { RecommenderUrl = "https://us.recommend.reapdeep.test" };

        var body = ReapDeep.Recommender.Infrastructure.RegionResponses.Body("us", host);

        Assert.Equal("recommender.wrong_region", body.Code);
        Assert.Equal("us", body.Region);
        Assert.Equal("https://us.recommend.reapdeep.test", body.RecommenderUrl);
    }
}
