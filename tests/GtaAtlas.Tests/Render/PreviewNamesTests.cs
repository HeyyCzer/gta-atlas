using GtaAtlas.Render;

namespace GtaAtlas.Tests.Render;

public class PedNamesTests
{
    [Fact]
    public void Names_components_as_their_files()
    {
        Assert.Equal("head_000_r", PedNames.Component(0, 0, 0x11));
        Assert.Equal("jbib_012_u", PedNames.Component(11, 12, 1));
        Assert.Equal(["lowr_003_r", "lowr_003_u", "lowr_003_m"], PedNames.ComponentCandidates(4, 3, 0x11));
        Assert.Equal("jbib_diff_004_c_uni", PedNames.ComponentTexture(11, 4, 2, race: 0));
        Assert.Equal("head_diff_000_a_whi", PedNames.ComponentTexture(0, 0, 0, race: 1));
    }

    [Fact]
    public void Names_props_as_their_files_and_folder()
    {
        Assert.Equal("p_head_015", PedNames.Prop(0, 15));
        Assert.Equal("p_lwrist_diff_002_b", PedNames.PropTexture(6, 2, 1));
        Assert.Equal("mp_m_freemode_01_p_mp_m_2023_02", PedNames.PropFolder("mp_m_freemode_01", "mp_m_freemode_01_mp_m_2023_02"));
        Assert.Equal("mp_m_freemode_01_p", PedNames.PropFolder("mp_m_freemode_01", "mp_m_freemode_01"));
    }

    [Fact]
    public void Titles_slots_the_file_format_does_not_know() => Assert.Equal("Slot 40", PedNames.Title(prop: true, 40));
}

public class ClipActorsTests
{
    private static readonly (string, string)[] Peds =
    [
        ("A_F_Y_Bevhills_05", "move_f@generic"),
        ("a_c_rottweiler", "creatures@rottweiler@move"),
        ("a_c_chop", "creatures@rottweiler@move"),
        ("a_c_cat_01", "creatures@cat@move"),
        ("mp_m_freemode_01", "move_m@generic"),
    ];

    [Theory]
    [InlineData("a_f_y_bevhills_05^4_dual-5", "a_f_y_bevhills_05")]
    [InlineData("prop_cs4_11_door-4", "prop_cs4_11_door")]
    [InlineData("idle_a", "idle_a")]
    public void Model_name_drops_the_cutscene_suffixes(string clip, string model) => Assert.Equal(model, ClipActors.ModelName(clip));

    [Theory]
    [InlineData("iaaj_ext-34", "a_f_y_bevhills_05^4_dual-34", "a_f_y_bevhills_05")] // named after its ped
    [InlineData("creatures@rottweiler@amb@world_dog_barking@idle_a", "idle_a", "a_c_chop")] // the animal's dictionary
    [InlineData("creatures@cat@move", "walk", "a_c_cat_01")]
    [InlineData("facials@p_m_two@variations@angry", "mood_angry_1", "player_two")]
    [InlineData("facials@gen_female@base", "mood_normal_1", ClipActors.Female)]
    [InlineData("anim@mp_player_intcelebrationfemale@face_palm", "face_palm", ClipActors.Female)]
    [InlineData("move_f@confident", "walk", ClipActors.Female)]
    [InlineData("amb@world_human_smoking@male@idle_a", "idle_a", ClipActors.Male)]
    [InlineData("missfbi3", "pose_f1", ClipActors.Male)]
    [InlineData("creatures@unknown@move", "walk", ClipActors.Male)]
    public void Picks_a_ped_that_fits(string dict, string clip, string ped) => Assert.Equal(ped, ClipActors.Ped(dict, clip, Peds));
}
