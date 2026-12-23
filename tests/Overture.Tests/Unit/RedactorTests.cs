using Overture.Contracts.Captures;
using Overture.Desktop.Inspector;
using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RedactorTests
{
    private const string Place = "Somewhere";

    [Test]
    public async Task RedactHeaders_Authorization_KeepsSchemeAndRedactsCredentials()
    {
        // Arrange
        var report = new RedactionReport();
        CapturedHeader[] headers = [new("Authorization", "Bearer abc.def.ghi"), new("Proxy-Authorization", "opaque")];

        // Act
        var redacted = Redactor.BuiltIn.RedactHeaders(headers, Place, report);

        // Assert
        await Assert.That(redacted[0].Value).IsEqualTo("Bearer [redacted]");
        await Assert.That(redacted[1].Value).IsEqualTo("[redacted]");
        await Assert.That(report.NamesIn(Place)).IsEquivalentTo(["Authorization", "Proxy-Authorization"]);
    }

    [Test]
    public async Task RedactHeaders_Cookies_RedactsEveryValueAndKeepsNamesAndAttributes()
    {
        // Arrange
        var report = new RedactionReport();
        CapturedHeader[] headers =
        [
            new("Cookie", "session=s3cr3t; theme=dark"),
            new("Set-Cookie", "id=a3fWa; Expires=Thu, 21 Oct 2027 07:28:00 GMT; Secure; HttpOnly")
        ];

        // Act
        var redacted = Redactor.BuiltIn.RedactHeaders(headers, Place, report);

        // Assert
        await Assert.That(redacted[0].Value).IsEqualTo("session=[redacted]; theme=[redacted]");
        await Assert.That(redacted[1].Value).IsEqualTo("id=[redacted]; Expires=Thu, 21 Oct 2027 07:28:00 GMT; Secure; HttpOnly");
        await Assert.That(report.Describe()).IsEqualTo("Somewhere: Cookie (2 values), Set-Cookie");
    }

    [Test]
    public async Task RedactHeaders_OrdinaryAndEmptyHeaders_StayUnchanged()
    {
        // Arrange
        var report = new RedactionReport();
        CapturedHeader[] headers =
        [
            new("Content-Type", "application/json"),
            new("Access-Control-Allow-Headers", "Authorization, Content-Type"),
            new("WWW-Authenticate", "Basic realm=\"api\""),
            new("X-Api-Key", string.Empty)
        ];

        // Act
        var redacted = Redactor.BuiltIn.RedactHeaders(headers, Place, report);

        // Assert
        await Assert.That(redacted).IsEquivalentTo(headers);
        await Assert.That(report.IsEmpty).IsTrue();
    }

    [Test]
    public async Task RedactHeaders_UrlHeadersWithSecretQueries_RedactsThemLikeTheRequestUrl()
    {
        // Arrange
        var report = new RedactionReport();
        CapturedHeader[] headers =
        [
            new("Location", "/callback?access_token=t0k3n&state=1"),
            new("Referer", "https://example.com/?api_key=k3y")
        ];

        // Act
        var redacted = Redactor.BuiltIn.RedactHeaders(headers, Place, report);

        // Assert
        await Assert.That(redacted[0].Value).IsEqualTo("/callback?access_token=[redacted]&state=1");
        await Assert.That(redacted[1].Value).IsEqualTo("https://example.com/?api_key=[redacted]");
        await Assert.That(report.NamesIn(Place)).IsEquivalentTo(["access_token", "api_key"]);
    }

    [Test]
    public async Task RedactUrl_UserInfoAndSecretQueryParameters_RedactsValuesAndKeepsTheRest()
    {
        // Arrange
        var report = new RedactionReport();
        const string Url = "https://ann:hunter2@example.com/callback?code=abc&state=xyz&access_token=t0k&page=2&api%5Fkey=k#top";

        // Act
        var redacted = Redactor.BuiltIn.RedactUrl(Url, Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo(
            "https://[redacted]@example.com/callback?code=[redacted]&state=xyz&access_token=[redacted]&page=2&api%5Fkey=[redacted]#top");
        await Assert.That(report.NamesIn(Place))
            .IsEquivalentTo(["user name and password", "code", "access_token", "api_key"]);
    }

    [Test]
    public async Task RedactText_Json_RedactsSecretStringsAtAnyDepthAndKeepsNumbers()
    {
        // Arrange
        var report = new RedactionReport();
        const string Json = """
            {"user":"ann","password":"p@ss","max_tokens":100,"auth":{"scheme":"oauth","expires":3600},"items":[{"apiKey":"k1"},{"apiKey":""}]}
            """;

        // Act
        var redacted = Redactor.BuiltIn.RedactText(Json, "application/json", Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo("""
            {
              "user": "ann",
              "password": "[redacted]",
              "max_tokens": 100,
              "auth": {
                "scheme": "[redacted]",
                "expires": 3600
              },
              "items": [
                {
                  "apiKey": "[redacted]"
                },
                {
                  "apiKey": ""
                }
              ]
            }
            """.ReplaceLineEndings("\n"));
        await Assert.That(report.NamesIn(Place)).IsEquivalentTo(["password", "auth", "apiKey"]);
    }

    [Test]
    public async Task RedactText_JsonInsideAJsonString_RedactsTheInnerFields()
    {
        // Arrange
        var report = new RedactionReport();
        const string Json = """{"received":"{\"user\":\"ann\",\"password\":\"p\"}"}""";

        // Act
        var redacted = Redactor.BuiltIn.RedactText(Json, "application/json", Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo("""
            {
              "received": "{\"user\":\"ann\",\"password\":\"[redacted]\"}"
            }
            """.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task RedactText_JsonCutShort_RedactsSecretFieldsIncludingOneCutOff()
    {
        // Arrange
        var report = new RedactionReport();
        const string Json = """{"name":"a","client_secret":"xyz","refresh_token":"abc""";

        // Act
        var redacted = Redactor.BuiltIn.RedactText(Json, "application/json", Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo("""{"name":"a","client_secret":"[redacted]","refresh_token":"[redacted]""");
    }

    [Test]
    public async Task RedactText_FormBody_RedactsSecretFields()
    {
        // Arrange
        var report = new RedactionReport();

        // Act
        var redacted = Redactor.BuiltIn.RedactText(
            "grant_type=password&username=ann&password=p%40ss", "application/x-www-form-urlencoded", Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo("grant_type=password&username=ann&password=[redacted]");
    }

    [Test]
    [Arguments("application/xml")]
    [Arguments("application/x-www-form-urlencoded")]
    [Arguments(null)]
    public async Task RedactText_Xml_RedactsSecretElementsAndKeepsTheLayout(string? mediaType)
    {
        // Arrange
        var report = new RedactionReport();
        const string Xml = "<?xml version=\"1.0\"?>\n<request>\n  <l>ann</l>\n  <p>a&amp;b=c</p>\n  <page>2</page>\n</request>";

        // Act
        var redacted = Redactor.BuiltIn.RedactText(Xml, mediaType, Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo(Xml.Replace("a&amp;b=c", "[redacted]", StringComparison.Ordinal));
        await Assert.That(report.NamesIn(Place)).IsEquivalentTo(["p"]);
    }

    [Test]
    [Arguments("<r><password/><n>1</n></r>", "<r><password/><n>1</n></r>")]
    [Arguments("<r><p></p><n>1</n></r>", "<r><p></p><n>1</n></r>")]
    [Arguments("<r><p><![CDATA[a<b]]></p><n>1</n></r>", "<r><p><![CDATA[[redacted]]]></p><n>1</n></r>")]
    [Arguments("<r><s:Password Type='x'>a</s:Password><n>1</n></r>", "<r><s:Password Type='[redacted]'>[redacted]</s:Password><n>1</n></r>")]
    [Arguments("<r user=\"ann\" pass = \"a>b\"><n>1</n></r>", "<r user=\"ann\" pass = \"[redacted]\"><n>1</n></r>")]
    [Arguments("<auth xmlns=\"urn:a\"><x>a</x><y/><z>b</z></auth><n>1</n>", "<auth xmlns=\"urn:a\"><x>[redacted]</x><y/><z>[redacted]</z></auth><n>1</n>")]
    [Arguments("<r><!-- <p> --><n>1 < 2</n></r>", "<r><!-- <p> --><n>1 < 2</n></r>")]
    [Arguments("<r><p>cut sho", "<r><p>[redacted]")]
    [Arguments("<r password=\"cut sho", "<r password=\"[redacted]")]
    [Arguments("<r><p><![CDATA[cut sho", "<r><p><![CDATA[[redacted]")]
    [Arguments("<", "<")]
    public async Task RedactText_XmlForms_RedactsSecretsOnly(string xml, string expected)
    {
        // Act
        var redacted = Redactor.BuiltIn.RedactText(xml, "text/xml", Place, new RedactionReport());

        // Assert
        await Assert.That(redacted).IsEqualTo(expected);
    }

    [Test]
    [Arguments("<p>Hello</p>", "text/html")]
    [Arguments("<!DOCTYPE html><p>Hello</p>", null)]
    [Arguments("<html xmlns=\"http://www.w3.org/1999/xhtml\"><p>Hello</p></html>", "application/xhtml+xml")]
    public async Task RedactText_HtmlParagraph_StaysUnchanged(string html, string? mediaType)
    {
        // Act
        var redacted = Redactor.BuiltIn.RedactText(html, mediaType, Place, new RedactionReport());

        // Assert
        await Assert.That(redacted).IsEqualTo(html);
    }

    [Test]
    [Arguments("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl here", "token [redacted] here", "JSON Web Token")]
    [Arguments("ghp_0123456789abcdefghijABCDEFGHIJ012345", "[redacted]", "GitHub token")]
    [Arguments("key=AKIAIOSFODNN7EXAMPLE;", "key=[redacted];", "AWS access key")]
    [Arguments("sk-ant-api03-abcdefghijklmnopqrstuvwx", "[redacted]", "secret API key")]
    [Arguments("Authorization: Bearer 0a1b2c3d4e5f6a7b8c9d", "Authorization: Bearer [redacted]", "authorization credentials")]
    [Arguments("-----BEGIN RSA PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----\n", "[redacted]\n", "private key")]
    public async Task RedactText_SecretShapedValues_Redacted(string text, string expected, string label)
    {
        // Arrange
        var report = new RedactionReport();

        // Act
        var redacted = Redactor.BuiltIn.RedactText(text, "text/plain", Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo(expected);
        await Assert.That(report.NamesIn(Place)).IsEquivalentTo([label]);
    }

    [Test]
    public async Task RedactText_ProseAboutAuthentication_StaysUnchanged()
    {
        // Arrange
        var report = new RedactionReport();
        const string Text = "Basic authentication and Bearer tokenization are described in the guide.";

        // Act
        var redacted = Redactor.BuiltIn.RedactText(Text, "text/plain", Place, report);

        // Assert
        await Assert.That(redacted).IsEqualTo(Text);
        await Assert.That(report.IsEmpty).IsTrue();
    }

    [Test]
    public async Task RedactBody_LongerThanSharedLength_CutsAndSaysSo()
    {
        // Arrange
        var report = new RedactionReport();
        var body = new DecodedBody(new string('a', 100), "text/plain", null);

        // Act
        var redacted = Redactor.BuiltIn.RedactBody(body, Place, report, length: 40);

        // Assert
        await Assert.That(redacted.Text).IsEqualTo(new string('a', 40));
        await Assert.That(redacted.IsTruncated).IsTrue();
    }

    [Test]
    public async Task Redact_ExtraName_RedactedWhereverItAppears()
    {
        // Arrange
        var redactor = new Redactor(new SecretNames(["tenant"]));
        var capture = Capture("https://example.com/?tenant=acme", [new("X-Tenant", "acme")]);
        var body = new DecodedBody("""{"tenant":"acme"}""", "application/json", null);

        // Act
        var redacted = redactor.Redact(capture, body, DecodedBody.None);

        // Assert
        await Assert.That(redacted.Url).IsEqualTo("https://example.com/?tenant=[redacted]");
        await Assert.That(redacted.RequestHeaders[0].Value).IsEqualTo("acme");
        await Assert.That(redacted.RequestBody.Text).Contains("\"tenant\": \"[redacted]\"");
    }

    private static CapturedExchange Capture(string url, IReadOnlyList<CapturedHeader> headers)
    {
        return new CapturedExchange
        {
            Id = 1,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "POST",
            Url = url,
            RequestHeaders = headers
        };
    }
}
