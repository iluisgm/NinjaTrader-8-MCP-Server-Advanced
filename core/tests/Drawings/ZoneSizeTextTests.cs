using AgentBridge.Core.Drawings;

namespace AgentBridge.Core.Tests.Drawings
{
    /// <summary>design/ideas/zone-size-labels.md: the cost text painted on every open-ended agent zone.</summary>
    public class ZoneSizeTextTests
    {
        [Fact]
        public void Mnq_zone_with_label()
        {
            Assert.Equal("ON low · $80.00 · 40 puntos", ZoneSizeText.Format(26180, 26140, "ON low", 2));
        }

        [Fact]
        public void Quarter_points_and_thousands()
        {
            Assert.Equal("$216.50 · 108.25 puntos", ZoneSizeText.Format(27144, 27035.75, null, 2));
            Assert.Equal("$1,082.50 · 108.25 puntos", ZoneSizeText.Format(27035.75, 27144, "  ", 10));
        }

        [Fact]
        public void Unknown_point_value_shows_points_only()
        {
            Assert.Equal("PP · 35 puntos", ZoneSizeText.Format(26475, 26440, "PP", 0));
        }

        // Panel 0..500 px, text 14 px high, top reserve 28 px.
        [Fact]
        public void Label_sits_inside_the_top_edge_of_a_tall_zone()
        {
            Assert.Equal(201f, ZoneSizeText.LabelY(200, 260, 14, 0, 500));
        }

        [Fact]
        public void Label_sits_above_a_thin_zone()
        {
            Assert.Equal(185f, ZoneSizeText.LabelY(200, 205, 14, 0, 500));
        }

        [Fact]
        public void Zone_running_off_the_top_puts_the_label_at_its_visible_bottom_not_under_the_buttons()
        {
            // 11-24: the red zone's top was above the screen and its text sat under LF Chart Move's buttons.
            Assert.Equal(45f, ZoneSizeText.LabelY(-30, 60, 14, 0, 500));
        }

        [Fact]
        public void Zone_barely_visible_at_the_top_puts_the_label_just_under_it()
        {
            Assert.Equal(21f, ZoneSizeText.LabelY(-30, 20, 14, 0, 500));
        }

        [Fact]
        public void Zone_off_screen_has_no_label_and_bottom_is_clamped()
        {
            Assert.Null(ZoneSizeText.LabelY(-80, -10, 14, 0, 500));
            Assert.Null(ZoneSizeText.LabelY(510, 560, 14, 0, 500));
            Assert.Equal(486f, ZoneSizeText.LabelY(495, 600, 14, 0, 500));
        }

        [Fact]
        public void Text_colour_is_lifted_toward_white()
        {
            float r, g, b;
            ZoneSizeText.TextColor("#0000FF", out r, out g, out b);
            Assert.Equal(0.4f, r, 0.001f);
            Assert.Equal(0.4f, g, 0.001f);
            Assert.Equal(1.0f, b, 0.001f);
            ZoneSizeText.TextColor("bad", out r, out g, out b);
            Assert.Equal(0.82f, r, 0.001f);
        }
    }
}
