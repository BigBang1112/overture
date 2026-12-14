using System.Text.Json.Serialization;

namespace Overture.Contracts.Ipc.Commands;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SetRecording), "set-recording")]
[JsonDerivedType(typeof(ConfigureInspection), "configure-inspection")]
[JsonDerivedType(typeof(PrepareCertificateAuthority), "prepare-ca")]
[JsonDerivedType(typeof(DeleteCertificateAuthority), "delete-ca")]
[JsonDerivedType(typeof(ConfigureRules), "configure-rules")]
[JsonDerivedType(typeof(SetRuleBodyLimit), "set-rule-body-limit")]
[JsonDerivedType(typeof(ResendRequest), "resend-request")]
[JsonDerivedType(typeof(ConfigureThrottling), "configure-throttling")]
public abstract record ProxyCommand;
