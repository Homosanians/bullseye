using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

public class SecretRedactorSpellingTests
{
    [Theory]
    [InlineData("password1")]
    [InlineData("pwd2")]
    [InlineData("password_confirm")]
    [InlineData("passwordConfirm")]
    [InlineData("accessToken")]
    [InlineData("access_token")]
    [InlineData("apiKey")]
    [InlineData("APIKey")]
    [InlineData("api-key")]
    [InlineData("clientSecret")]
    [InlineData("mypass")]
    [InlineData("password[]")]
    [InlineData("pwd[0]")]
    public void Real_spellings_of_a_secret_name_are_masked(string name)
    {
        Assert.Equal($"rtsp://h/live?{name}=***", SecretRedactor.RedactAddress($"rtsp://h/live?{name}=hunter2"));
        Assert.True(SecretRedactor.HoldsPasswordParameter($"rtsp://h/live?{name}=hunter2"));
    }

    [Theory]
    [InlineData("monkey")]
    [InlineData("compass")]
    [InlineData("bypass")]
    [InlineData("keyboard")]
    [InlineData("author")]
    [InlineData("authority")]
    [InlineData("tokens")]
    [InlineData("passenger")]
    [InlineData("channel")]
    public void Ordinary_words_that_contain_a_secret_word_are_left_alone(string name)
    {
        string address = $"rtsp://h/live?{name}=1&x=2";

        Assert.Equal(address, SecretRedactor.RedactAddress(address));
        Assert.False(SecretRedactor.HoldsPasswordParameter(address));
    }

    [Theory]
    [InlineData("rtsp://h/live?pwd=pa;ss=word", "rtsp://h/live?pwd=***")]
    [InlineData("rtsp://h/live?token=a;b=c&d=e", "rtsp://h/live?token=***")]
    [InlineData("rtsp://h/pwd=a;b=c/live", "rtsp://h/pwd=***/live")]
    public void A_semicolon_ends_no_value_in_a_query_and_ends_one_in_a_path_only_before_a_known_key(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Theory]
    [InlineData("login failed: password: hunter2 for cam", "login failed: password: *** for cam")]
    [InlineData("password = hunter2", "password = ***")]
    [InlineData("Token :abc def", "Token :*** def")]
    [InlineData("client_secret =  abc", "client_secret =  ***")]
    [InlineData("X-Api-Key: abc123 sent", "X-Api-Key: *** sent")]
    [InlineData("the password: ", "the password: ")]
    public void A_plain_name_may_have_spaces_around_its_separator(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(text));
    }

    [Theory]
    [InlineData("key: not found")]
    [InlineData("pass: ok")]
    [InlineData("Auth: 401 Unauthorized, retrying")]
    [InlineData("auth = nothing")]
    [InlineData("key = 5")]
    public void A_vague_name_needs_its_value_to_follow_at_once(string text)
    {
        Assert.Equal(text, SecretRedactor.RedactAddress(text));
    }

    [Theory]
    [InlineData("Authorization: Bearer abc.def", "Authorization: ***")]
    [InlineData("authorization: basic YWJj\nnext", "authorization: ***\nnext")]
    [InlineData("Authorization=Bearer abc.def", "Authorization=***")]
    [InlineData("rtsp://h/live?Authorization=Bearer%20abc", "rtsp://h/live?Authorization=***")]
    [InlineData("Auth: Digest username=\"a\", response=\"b\"\nok", "Auth: ***\nok")]
    [InlineData("Authorization: abc", "Authorization: ***")]
    public void An_authorization_with_a_scheme_is_masked_with_the_scheme(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(text));
    }

    [Theory]
    [InlineData("refused Bearer Zm9vYmFy_-x.y~z+/=", "refused Bearer ***")]
    [InlineData("header was bearer abc123 from 192.0.2.30", "header was bearer *** from 192.0.2.30")]
    [InlineData("[\"Bearer\tsecret-value\"]", "[\"Bearer\t***\"]")]
    [InlineData("Bearer", "Bearer")]
    [InlineData("a bearer: none", "a bearer: none")]
    [InlineData("forbearer abc", "forbearer abc")]
    public void A_bearer_credential_on_its_own_is_masked(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(text));
        Assert.Equal(expected != text, SecretRedactor.HoldsPasswordParameter(text));
    }

    [Fact]
    public void A_value_ends_at_a_double_quote_so_a_json_line_keeps_its_other_fields()
    {
        Assert.Equal(
            "{\"url\":\"rtsp://h/live?pwd=***\",\"cam\":\"gate\"}",
            SecretRedactor.RedactAddress("{\"url\":\"rtsp://h/live?pwd=x\",\"cam\":\"gate\"}"));
        Assert.Equal(
            "{\"password\":\"***\",\"cam\":\"gate\"}",
            SecretRedactor.RedactAddress("{\"password\":\"hun ter2\",\"cam\":\"gate\"}"));
        Assert.Equal(
            "{\"pwd\": \"***\", \"cam\": \"gate\"}",
            SecretRedactor.RedactAddress("{\"pwd\": \"hunter2\", \"cam\": \"gate\"}"));
    }

    [Theory]
    [InlineData("x://pwd=hunter2", "x://pwd=***")]
    [InlineData("rtsp://h:554;pwd=hunter2/live", "rtsp://h:554;pwd=***/live")]
    public void A_parameter_right_after_an_authority_that_never_ends_in_a_slash_is_found(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Theory]
    [InlineData("rtsp://h/live?%75ser=bob&pwd=x", "rtsp://h/live?%75ser=***&pwd=***")]
    [InlineData("rtsp://h/live?Us%65rname=bob&pwd=x", "rtsp://h/live?Us%65rname=***&pwd=***")]
    [InlineData("rtsp://h/live?user=bob", "rtsp://h/live?user=bob")]
    public void An_encoded_user_name_parameter_is_masked_beside_a_secret(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }
}
