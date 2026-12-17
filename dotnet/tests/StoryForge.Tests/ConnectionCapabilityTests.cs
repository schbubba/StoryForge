using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Workflows;

namespace StoryForge.Tests;

/// <summary>The host capability issuer writes owner key files and signed ES256 tokens.</summary>
public sealed class ConnectionCapabilityTests
{
    [Fact]
    public void Issuer_writes_public_jwks_and_signs_a_bounded_token()
    {
        var root = Path.Combine(Path.GetTempPath(), "sf-cap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var issuer = CapabilityTokenIssuer.Ensure(root);
            var publicPath = issuer.PublicKeyPath;
            var privatePath = Path.Combine(
                root,
                "capabilities",
                CapabilityTokenIssuer.PrivateKeyFileName);
            Assert.True(File.Exists(publicPath));
            Assert.True(File.Exists(privatePath));

            using var publicDocument = JsonDocument.Parse(File.ReadAllText(publicPath));
            var key = publicDocument.RootElement.GetProperty("keys")[0];
            Assert.Equal(issuer.KeyId, key.GetProperty("kid").GetString());
            Assert.Equal("EC", key.GetProperty("kty").GetString());
            Assert.Equal("P-256", key.GetProperty("crv").GetString());

            var issuedAt = DateTimeOffset.Parse("2026-12-16T12:00:00Z");
            var token = issuer.Issue(
                "run_one",
                "step_one",
                2,
                "project_one",
                "conn_one",
                "chat",
                TimeSpan.FromSeconds(30),
                issuedAt);
            var parts = token.Split('.');
            Assert.Equal(3, parts.Length);
            using var header = JsonDocument.Parse(Base64UrlText(parts[0]));
            using var payload = JsonDocument.Parse(Base64UrlText(parts[1]));
            Assert.Equal("ES256", header.RootElement.GetProperty("alg").GetString());
            Assert.Equal(issuer.KeyId, header.RootElement.GetProperty("kid").GetString());
            Assert.Equal(1, payload.RootElement.GetProperty("ver").GetInt32());
            Assert.Equal("run_one", payload.RootElement.GetProperty("runId").GetString());
            Assert.Equal("step_one", payload.RootElement.GetProperty("stepId").GetString());
            Assert.Equal(2, payload.RootElement.GetProperty("attempt").GetInt32());
            Assert.Equal("project_one", payload.RootElement.GetProperty("projectId").GetString());
            Assert.Equal("conn_one", payload.RootElement.GetProperty("connectionId").GetString());
            Assert.Equal(
                "chat",
                payload.RootElement.GetProperty("operations")[0].GetString());
            Assert.Equal("storyforge-runtime", payload.RootElement.GetProperty("aud").GetString());
            var iat = payload.RootElement.GetProperty("iat").GetInt64();
            var exp = payload.RootElement.GetProperty("exp").GetInt64();
            Assert.Equal(30, exp - iat);
            var second = issuer.Issue(
                "run_one",
                "step_one",
                2,
                "project_one",
                "conn_one",
                "chat",
                TimeSpan.FromSeconds(30),
                issuedAt);
            using var secondPayload = JsonDocument.Parse(Base64UrlText(second.Split('.')[1]));
            Assert.NotEqual(
                payload.RootElement.GetProperty("jti").GetString(),
                secondPayload.RootElement.GetProperty("jti").GetString());

            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = Base64Url(key.GetProperty("x").GetString()!),
                    Y = Base64Url(key.GetProperty("y").GetString()!),
                },
            };
            using var verifier = ECDsa.Create(parameters);
            var signingInput = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            var signature = Base64Url(parts[2]);
            Assert.True(verifier.VerifyData(
                signingInput,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Issuer_reuses_the_host_key_on_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "sf-cap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string keyId;
            string publicKey;
            using (var first = CapabilityTokenIssuer.Ensure(root))
            {
                keyId = first.KeyId;
                publicKey = File.ReadAllText(first.PublicKeyPath);
            }

            using var second = CapabilityTokenIssuer.Ensure(root);
            Assert.Equal(keyId, second.KeyId);
            Assert.Equal(publicKey, File.ReadAllText(second.PublicKeyPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Base64UrlText(string value) =>
        Encoding.UTF8.GetString(Base64Url(value));

    private static byte[] Base64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }
}
