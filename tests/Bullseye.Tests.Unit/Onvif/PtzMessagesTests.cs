using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>The PTZ requests and the reading of a camera's PTZ replies, against replies shaped as cameras write them.</summary>
public class PtzMessagesTests
{
    private const string NodesReply = """
        <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope"><SOAP-ENV:Body>
        <tptz:GetNodesResponse xmlns:tptz="http://www.onvif.org/ver20/ptz/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
          <tptz:PTZNode token="PTZNodeToken" FixedHomePosition="false">
            <tt:Name>PTZNode</tt:Name>
            <tt:SupportedPTZSpaces>
              <tt:AbsolutePanTiltPositionSpace><tt:URI>http://www.onvif.org/ver10/tptz/PanTiltSpaces/PositionGenericSpace</tt:URI><tt:XRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:XRange><tt:YRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:YRange></tt:AbsolutePanTiltPositionSpace>
              <tt:AbsoluteZoomPositionSpace><tt:URI>http://www.onvif.org/ver10/tptz/ZoomSpaces/PositionGenericSpace</tt:URI><tt:XRange><tt:Min>0</tt:Min><tt:Max>1</tt:Max></tt:XRange></tt:AbsoluteZoomPositionSpace>
              <tt:RelativePanTiltTranslationSpace><tt:URI>http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationGenericSpace</tt:URI><tt:XRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:XRange><tt:YRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:YRange></tt:RelativePanTiltTranslationSpace>
              <tt:RelativePanTiltTranslationSpace><tt:URI>http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationSpaceFov</tt:URI><tt:XRange><tt:Min>-100</tt:Min><tt:Max>100</tt:Max></tt:XRange><tt:YRange><tt:Min>-100</tt:Min><tt:Max>100</tt:Max></tt:YRange></tt:RelativePanTiltTranslationSpace>
              <tt:ContinuousPanTiltVelocitySpace><tt:URI>http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace</tt:URI><tt:XRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:XRange><tt:YRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:YRange></tt:ContinuousPanTiltVelocitySpace>
              <tt:ContinuousZoomVelocitySpace><tt:URI>http://www.onvif.org/ver10/tptz/ZoomSpaces/VelocityGenericSpace</tt:URI><tt:XRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:XRange></tt:ContinuousZoomVelocitySpace>
            </tt:SupportedPTZSpaces>
            <tt:MaximumNumberOfPresets>255</tt:MaximumNumberOfPresets>
            <tt:HomeSupported>true</tt:HomeSupported>
          </tptz:PTZNode>
        </tptz:GetNodesResponse></SOAP-ENV:Body></SOAP-ENV:Envelope>
        """;

    private const string StatusReply = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tptz:GetStatusResponse xmlns:tptz="http://www.onvif.org/ver20/ptz/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
        <tptz:PTZStatus><tt:Position><tt:PanTilt x="0.25" y="-0.5"/><tt:Zoom x="0.1"/></tt:Position>
        <tt:MoveStatus><tt:PanTilt>MOVING</tt:PanTilt><tt:Zoom>IDLE</tt:Zoom></tt:MoveStatus><tt:UtcTime>2026-10-22T10:00:00Z</tt:UtcTime></tptz:PTZStatus>
        </tptz:GetStatusResponse></s:Body></s:Envelope>
        """;

    [Fact]
    public void A_node_gives_its_ranges_the_preset_count_and_what_it_claims_of_home()
    {
        PtzNode node = PtzMessages.ParseNode(NodesReply, "PTZNodeToken")!;

        Assert.Equal(255, node.MaxPresets);
        Assert.True(node.HomeSupported);
        Assert.Equal(new PtzRange(-1, 1), node.AbsolutePan);
        Assert.Equal(new PtzRange(0, 1), node.AbsoluteZoom);
        Assert.Equal(new PtzRange(-1, 1), node.ContinuousPan);
        Assert.Equal(new PtzRange(-1, 1), node.ContinuousZoom);
        Assert.True(node.CanAbsolute);
        Assert.True(node.CanContinuous);
    }

    [Fact]
    public void A_node_with_a_fixed_home_position_says_so_and_one_without_the_attribute_does_not()
    {
        string fixedReply = NodesReply.Replace("FixedHomePosition=\"false\"", "FixedHomePosition=\"true\"", StringComparison.Ordinal);
        string absent = NodesReply.Replace(" FixedHomePosition=\"false\"", string.Empty, StringComparison.Ordinal);

        Assert.True(PtzMessages.ParseNode(fixedReply, null)!.FixedHomePosition);
        Assert.False(PtzMessages.ParseNode(NodesReply, null)!.FixedHomePosition);
        Assert.False(PtzMessages.ParseNode(absent, null)!.FixedHomePosition);
    }

    [Fact]
    public void A_node_that_says_home_is_not_supported_is_read_as_having_none()
    {
        string reply = NodesReply.Replace("<tt:HomeSupported>true</tt:HomeSupported>", "<tt:HomeSupported>false</tt:HomeSupported>", StringComparison.Ordinal);

        Assert.False(PtzMessages.ParseNode(reply, null)!.HomeSupported);
    }

    [Fact]
    public void The_go_home_and_set_home_requests_name_the_profile_and_nothing_else()
    {
        string go = PtzMessages.GotoHomePosition("main_token");
        string set = PtzMessages.SetHomePosition("main_token");

        Assert.StartsWith("<GotoHomePosition xmlns=\"http://www.onvif.org/ver20/ptz/wsdl\">", go, StringComparison.Ordinal);
        Assert.Contains("<ProfileToken>main_token</ProfileToken>", go, StringComparison.Ordinal);
        Assert.EndsWith("</GotoHomePosition>", go, StringComparison.Ordinal);
        Assert.StartsWith("<SetHomePosition xmlns=\"http://www.onvif.org/ver20/ptz/wsdl\">", set, StringComparison.Ordinal);
        Assert.Contains("<ProfileToken>main_token</ProfileToken>", set, StringComparison.Ordinal);
        Assert.EndsWith("</SetHomePosition>", set, StringComparison.Ordinal);
        Assert.DoesNotContain("Speed", go, StringComparison.Ordinal);
    }

    [Fact]
    public void The_field_of_view_translation_space_is_kept_apart_from_the_generic_one()
    {
        PtzNode node = PtzMessages.ParseNode(NodesReply, null)!;

        Assert.Equal(new PtzRange(-100, 100), node.FovPan);
        Assert.Equal(new PtzRange(-100, 100), node.FovTilt);
        Assert.Equal(new PtzRange(-1, 1), node.RelativePan);
        Assert.True(node.HasFovPanTilt);
        Assert.Null(node.FovZoom);
    }

    [Fact]
    public void A_node_that_lists_no_absolute_space_cannot_move_absolutely()
    {
        string reply = NodesReply.Replace("AbsolutePanTiltPositionSpace", "Ignored", StringComparison.Ordinal);

        PtzNode node = PtzMessages.ParseNode(reply, null)!;

        Assert.False(node.CanAbsolute);
        Assert.Null(node.AbsolutePan);
    }

    [Fact]
    public void A_reply_with_no_node_gives_none()
    {
        Assert.Null(PtzMessages.ParseNode("<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body/></s:Envelope>", null));
        Assert.Null(PtzMessages.ParseNode("not xml", null));
    }

    [Fact]
    public void A_status_gives_the_position_and_what_is_moving()
    {
        PtzStatus status = PtzMessages.ParseStatus(StatusReply);

        Assert.Equal(new PtzPosition(0.25, -0.5, 0.1), status.Position);
        Assert.Equal(PtzMoveState.Moving, status.PanTilt);
        Assert.Equal(PtzMoveState.Idle, status.Zoom);
        Assert.True(status.Moving);
    }

    [Fact]
    public void A_status_without_a_position_reports_none_and_a_camera_that_says_nothing_of_moving_is_not_moving()
    {
        const string Reply = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><GetStatusResponse><PTZStatus><MoveStatus/></PTZStatus></GetStatusResponse></s:Body></s:Envelope>";

        PtzStatus status = PtzMessages.ParseStatus(Reply);

        Assert.Null(status.Position);
        Assert.False(status.Moving);
        Assert.Equal(PtzMoveState.Unknown, status.PanTilt);
    }

    [Fact]
    public void A_reply_that_is_no_status_is_unreadable()
    {
        OnvifException error = Assert.Throws<OnvifException>(() => PtzMessages.ParseStatus("<a/>"));

        Assert.Equal(OnvifFailure.UnreadableReply, error.Failure);
    }

    [Fact]
    public void Presets_are_listed_with_their_token_name_and_position_and_those_without_a_token_are_left_out()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tptz:GetPresetsResponse xmlns:tptz="http://www.onvif.org/ver20/ptz/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
            <tptz:Preset token="1"><tt:Name>Preset001</tt:Name><tt:PTZPosition><tt:PanTilt x="0.5" y="0"/><tt:Zoom x="0"/></tt:PTZPosition></tptz:Preset>
            <tptz:Preset token="7"><tt:Name> Door </tt:Name></tptz:Preset>
            <tptz:Preset><tt:Name>No token</tt:Name></tptz:Preset>
            </tptz:GetPresetsResponse></s:Body></s:Envelope>
            """;

        IReadOnlyList<PtzPreset> presets = PtzMessages.ParsePresets(Reply);

        Assert.Equal(2, presets.Count);
        Assert.Equal(new PtzPreset("1", "Preset001", new PtzPosition(0.5, 0, 0)), presets[0]);
        Assert.Equal(new PtzPreset("7", "Door", null), presets[1]);
    }

    [Fact]
    public void A_set_preset_reply_gives_the_token_the_camera_chose()
    {
        const string Reply = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><tptz:SetPresetResponse xmlns:tptz=\"http://www.onvif.org/ver20/ptz/wsdl\"><tptz:PresetToken>12</tptz:PresetToken></tptz:SetPresetResponse></s:Body></s:Envelope>";

        Assert.Equal("12", PtzMessages.ParseSetPresetToken(Reply));
        Assert.Null(PtzMessages.ParseSetPresetToken("<a/>"));
    }

    [Fact]
    public void Profiles_with_a_ptz_configuration_name_their_node()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><trt:GetProfilesResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
            <trt:Profiles token="sub"><tt:Name>sub</tt:Name></trt:Profiles>
            <trt:Profiles token="main"><tt:Name>main</tt:Name><tt:PTZConfiguration token="cfg"><tt:Name>PTZ</tt:Name><tt:NodeToken>PTZNodeToken</tt:NodeToken></tt:PTZConfiguration></trt:Profiles>
            </trt:GetProfilesResponse></s:Body></s:Envelope>
            """;

        PtzProfile profile = Assert.Single(PtzMessages.ParsePtzProfiles(Reply));

        Assert.Equal(new PtzProfile("main", "PTZNodeToken"), profile);
    }

    [Fact]
    public void A_continuous_move_names_the_velocities_the_timeout_and_the_profile()
    {
        string request = PtzMessages.ContinuousMove("main", 0.5, -0.25, 0, TimeSpan.FromMilliseconds(800));

        Assert.Contains("<ProfileToken>main</ProfileToken>", request, StringComparison.Ordinal);
        Assert.Contains("x=\"0.5\" y=\"-0.25\"", request, StringComparison.Ordinal);
        Assert.Contains("<Timeout>PT0.8S</Timeout>", request, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(400, 1)]
    [InlineData(864, 1)]
    [InlineData(1000, 1)]
    [InlineData(1200, 2)]
    [InlineData(5000, 5)]
    public void The_timeout_a_camera_is_told_is_whole_seconds_rounded_up_and_at_least_one(int milliseconds, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), PtzMessages.CameraTimeout(TimeSpan.FromMilliseconds(milliseconds)));

    [Fact]
    public void A_continuous_move_with_the_nodes_spaces_names_them_and_signs_are_kept()
    {
        const string panTiltSpace = "http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace";
        string request = PtzMessages.ContinuousMove("main", -0.4, 0.4, -0.2, TimeSpan.FromSeconds(1), panTiltSpace, "http://www.onvif.org/ver10/tptz/ZoomSpaces/VelocityGenericSpace");

        Assert.Contains($"x=\"-0.4\" y=\"0.4\" space=\"{panTiltSpace}\"", request, StringComparison.Ordinal);
        Assert.Contains("<Zoom xmlns=\"http://www.onvif.org/ver10/schema\" x=\"-0.2\" space=\"http://www.onvif.org/ver10/tptz/ZoomSpaces/VelocityGenericSpace\"/>", request, StringComparison.Ordinal);
    }

    [Fact]
    public void A_node_that_lists_several_velocity_spaces_is_read_in_the_generic_one()
    {
        const string reply = """
            <e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope"><e:Body><tptz:GetNodesResponse xmlns:tptz="http://www.onvif.org/ver20/ptz/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
              <tptz:PTZNode token="n"><tt:SupportedPTZSpaces>
                <tt:ContinuousPanTiltVelocitySpace><tt:URI>http://example.invalid/own/DegreesPerSecond</tt:URI><tt:XRange><tt:Min>-100</tt:Min><tt:Max>100</tt:Max></tt:XRange><tt:YRange><tt:Min>-100</tt:Min><tt:Max>100</tt:Max></tt:YRange></tt:ContinuousPanTiltVelocitySpace>
                <tt:ContinuousPanTiltVelocitySpace><tt:URI>http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace</tt:URI><tt:XRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:XRange><tt:YRange><tt:Min>-1</tt:Min><tt:Max>1</tt:Max></tt:YRange></tt:ContinuousPanTiltVelocitySpace>
              </tt:SupportedPTZSpaces></tptz:PTZNode></tptz:GetNodesResponse></e:Body></e:Envelope>
            """;

        PtzNode node = PtzMessages.ParseNode(reply, "n")!;

        Assert.Equal(new PtzRange(-1, 1), node.ContinuousPan);
        Assert.Equal("http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace", node.ContinuousPanTiltSpace);
    }

    [Fact]
    public void Numbers_are_written_with_a_point_whatever_the_culture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            Assert.Contains("x=\"0.5\"", PtzMessages.ContinuousMove("p", 0.5, 0, 0, TimeSpan.FromSeconds(1)), StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void A_relative_move_in_the_field_of_view_space_is_the_fov_request_with_both_spaces_named()
    {
        string fov = PtzMessages.RelativeMove("main", new PtzRelativeMove(-10, 25, 5, Fov: true));

        Assert.Equal(
            "<RelativeMove xmlns=\"http://www.onvif.org/ver20/ptz/wsdl\"><ProfileToken>main</ProfileToken><Translation>"
            + "<PanTilt xmlns=\"http://www.onvif.org/ver10/schema\" x=\"-10\" y=\"25\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationSpaceFov\"/>"
            + "<Zoom xmlns=\"http://www.onvif.org/ver10/schema\" x=\"5\" space=\"http://www.onvif.org/ver10/tptz/ZoomSpaces/TranslationSpaceFov\"/>"
            + "</Translation></RelativeMove>",
            fov);
        Assert.DoesNotContain("<Zoom", PtzMessages.RelativeMove("main", new PtzRelativeMove(10, -5, null, Fov: true)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_move_in_the_generic_space_names_the_space_so_no_camera_reads_it_in_its_default()
    {
        string generic = PtzMessages.RelativeMove("main", new PtzRelativeMove(0.1, 0.05, 0.2, Fov: false));
        string named = PtzMessages.RelativeMove("main", new PtzRelativeMove(0.1, 0.05, null, Fov: false), "http://example.invalid/own/Translation");

        Assert.Contains("x=\"0.1\" y=\"0.05\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationGenericSpace\"", generic, StringComparison.Ordinal);
        Assert.Contains("<Zoom xmlns=\"http://www.onvif.org/ver10/schema\" x=\"0.2\" space=\"http://www.onvif.org/ver10/tptz/ZoomSpaces/TranslationGenericSpace\"/>", generic, StringComparison.Ordinal);
        Assert.Contains("space=\"http://example.invalid/own/Translation\"", named, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_element_of_a_continuous_move_names_its_space_even_an_axis_at_rest()
    {
        string pan = PtzMessages.ContinuousMove("main", -0.4, 0, 0, TimeSpan.FromSeconds(1));
        string zoom = PtzMessages.ContinuousMove("main", 0, 0, 0.4, TimeSpan.FromSeconds(1));

        Assert.Contains("x=\"-0.4\" y=\"0\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace\"", pan, StringComparison.Ordinal);
        Assert.Contains("<Zoom xmlns=\"http://www.onvif.org/ver10/schema\" x=\"0\" space=\"http://www.onvif.org/ver10/tptz/ZoomSpaces/VelocityGenericSpace\"/>", pan, StringComparison.Ordinal);
        Assert.Contains("x=\"0\" y=\"0\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace\"", zoom, StringComparison.Ordinal);
    }

    [Fact]
    public void A_continuous_move_leaves_out_an_element_the_node_has_no_space_for()
    {
        string panOnly = PtzMessages.ContinuousMove("main", 0.4, 0, 0, TimeSpan.FromSeconds(1), includePanTilt: true, includeZoom: false);
        string zoomOnly = PtzMessages.ContinuousMove("main", 0, 0, 0.4, TimeSpan.FromSeconds(1), includePanTilt: false, includeZoom: true);

        Assert.DoesNotContain("<Zoom", panOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("<PanTilt", zoomOnly, StringComparison.Ordinal);
    }

    [Fact]
    public void A_node_keeps_the_uri_of_each_space_it_lists_and_prefers_the_generic_translation_space()
    {
        PtzNode node = PtzMessages.ParseNode(NodesReply, "PTZNodeToken")!;

        Assert.Equal("http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationGenericSpace", node.RelativePanTiltSpace);
        Assert.Equal("http://www.onvif.org/ver10/tptz/PanTiltSpaces/PositionGenericSpace", node.AbsolutePanTiltSpace);
        Assert.Equal("http://www.onvif.org/ver10/tptz/ZoomSpaces/PositionGenericSpace", node.AbsoluteZoomSpace);
    }

    [Fact]
    public void An_absolute_move_names_its_spaces()
    {
        string absolute = PtzMessages.AbsoluteMove("main", new PtzPosition(0.5, -0.5, 0.25));

        Assert.Contains("x=\"0.5\" y=\"-0.5\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/PositionGenericSpace\"", absolute, StringComparison.Ordinal);
        Assert.Contains("x=\"0.25\" space=\"http://www.onvif.org/ver10/tptz/ZoomSpaces/PositionGenericSpace\"", absolute, StringComparison.Ordinal);
    }

    [Fact]
    public void An_absolute_move_without_a_zoom_leaves_it_out_and_a_stop_names_what_it_stops()
    {
        string absolute = PtzMessages.AbsoluteMove("main", new PtzPosition(0.5, 0.5, null));
        string stop = PtzMessages.Stop("main", panTilt: true, zoom: false);

        Assert.DoesNotContain("<Zoom", absolute, StringComparison.Ordinal);
        Assert.Contains("<PanTilt>true</PanTilt><Zoom>false</Zoom>", stop, StringComparison.Ordinal);
    }

    [Fact]
    public void A_preset_name_and_token_are_escaped()
    {
        string request = PtzMessages.SetPreset("main", "A <b> & c", "t&1");

        Assert.Contains("<PresetName>A &lt;b&gt; &amp; c</PresetName>", request, StringComparison.Ordinal);
        Assert.Contains("<PresetToken>t&amp;1</PresetToken>", request, StringComparison.Ordinal);
        Assert.DoesNotContain("PresetToken", PtzMessages.SetPreset("main", "x", null), StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_a_preset_names_the_profile_and_the_escaped_token()
    {
        string request = PtzMessages.RemovePreset("main", "t&1");

        Assert.Contains("<ProfileToken>main</ProfileToken>", request, StringComparison.Ordinal);
        Assert.Contains("<PresetToken>t&amp;1</PresetToken></RemovePreset>", request, StringComparison.Ordinal);
    }
}
