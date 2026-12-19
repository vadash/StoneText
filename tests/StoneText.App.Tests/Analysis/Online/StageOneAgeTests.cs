using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The Stage 1 age tag: the schema asks for a coarse bucket, the parser keeps only the five
/// words, clusters vote a consensus age, and the System row stays age- and gender-unknown
/// instead of fixed female.
/// </summary>
public sealed class StageOneAgeTests
{
    [Fact]
    public void Stage_one_speakers_carry_the_coarse_age_bucket()
    {
        StageOneResult result = StageOneResult.Parse(
            """
            {"speakers":[
              {"id":"S1","name":"Kid","aliases":[],"gender":"female","age":"child","viewpoint":false,"proper":true},
              {"id":"S2","name":"Elder","aliases":[],"gender":"male","age":"elderly","viewpoint":false,"proper":true},
              {"id":"S3","name":"Mystery","aliases":[],"gender":"unknown","age":"ancient","viewpoint":false,"proper":true}
            ],"assignments":{"k1":"S1","k2":"S2","k3":"S3"}}
            """,
            "age-block");

        Assert.Equal("child", result.Speakers[0].Age);
        Assert.Equal("elderly", result.Speakers[1].Age);
        Assert.Equal("unknown", result.Speakers[2].Age);
    }

    [Fact]
    public void The_stage_one_prompt_names_the_age_field()
    {
        Assert.Contains("\"age\"", StageOnePrompt.SchemaText, StringComparison.Ordinal);
        Assert.Contains("child", StageOnePrompt.Rules, StringComparison.Ordinal);
    }

    private static StageOneOccurrence Occurrence(
        string name, string gender, string age, int sentenceIndex) => new(
            BlockIndex: 0,
            SpineIndex: 0,
            LocalId: "S1",
            Name: name,
            Aliases: [],
            CleanedAliases: [],
            Gender: gender,
            Viewpoint: false,
            SentenceIndices: [sentenceIndex],
            Texts: [$"\"Line {sentenceIndex},\" {name} said."],
            Spans: [new SourceSpan(0, sentenceIndex * 100, sentenceIndex * 100 + 10)],
            Proper: true,
            Age: age);

    [Fact]
    public void Clusters_project_a_consensus_age_onto_the_review_row()
    {
        var cluster = new SpeakerCluster(0, "mara", isSystem: false, isFoldable: true);
        cluster.Add(Occurrence("Mara", "female", "adult", 0), 0);
        cluster.Add(Occurrence("Mara", "female", "adult", 1), 1);
        cluster.Add(Occurrence("Mara", "female", "child", 2), 2);

        AnalysisResult result = SpeakerClusters.Project([cluster], []);

        CharacterReview row = Assert.Single(result.Characters);
        Assert.Equal(VoiceAge.Adult, row.Age);
    }

    [Fact]
    public void The_system_row_is_gender_and_age_unknown()
    {
        var cluster = new SpeakerCluster(0, "system", isSystem: true, isFoldable: false);
        cluster.Add(Occurrence("System", "female", "adult", 0), 0);

        AnalysisResult result = SpeakerClusters.Project([cluster], []);

        CharacterReview row = Assert.Single(result.Characters);
        Assert.Equal("unknown", row.GenderTagByOriginalId[row.CharacterId]);
        Assert.Equal(VoiceAge.Unknown, row.Age);
    }

    [Fact]
    public void A_character_checkpoint_round_trips_its_age()
    {
        AnalysisResult analysis = AnalysisResult.FromJson(
            """
            {"characters":[
              {"character_id":"1","display_name":"Kid","passage_count":2,"age":"child","spans":[]}
            ]}
            """,
            "inline-age");

        CharacterReview row = Assert.Single(analysis.Characters);
        Assert.Equal(VoiceAge.Child, row.Age);
        Assert.Contains("\"age\":\"child\"", analysis.ToJson(), StringComparison.Ordinal);

        AnalysisResult restored = AnalysisResult.FromJson(analysis.ToJson(), "inline-age-again");
        Assert.Equal(VoiceAge.Child, Assert.Single(restored.Characters).Age);
    }
}
