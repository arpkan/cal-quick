using System;
using System.Reflection;

namespace CalQuick
{
    /// <summary>
    /// Compile-time public desktop OAuth defaults (RFC 8252) injected via MSBuild
    /// AssemblyMetadata in official GitHub Actions release builds. Tracked git source
    /// keeps empty defaults so forks never collide with the official app registration.
    /// </summary>
    public static class OAuthDefaults
    {
        public const string OutlookClientIdMetadataKey = "CalQuick.OutlookClientId";
        public const string GoogleClientIdMetadataKey = "CalQuick.GoogleClientId";
        public const string GoogleClientSecretMetadataKey = "CalQuick.GoogleClientSecret";

        public static string BuiltInOutlookClientId { get; } = ReadMetadata(OutlookClientIdMetadataKey);
        public static string BuiltInGoogleClientId { get; } = ReadMetadata(GoogleClientIdMetadataKey);
        public static string BuiltInGoogleClientSecret { get; } = ReadMetadata(GoogleClientSecretMetadataKey);

        public static bool HasBuiltInOutlookClientId => !string.IsNullOrWhiteSpace(BuiltInOutlookClientId);
        public static bool HasBuiltInGoogleClientId => !string.IsNullOrWhiteSpace(BuiltInGoogleClientId);

        public static string ResolveEffective(string? userOverride, string builtInDefault)
        {
            string custom = (userOverride ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(custom)) return custom;
            return (builtInDefault ?? string.Empty).Trim();
        }

        /// <summary>
        /// Resolves effective Google desktop OAuth credentials strictly in order:
        /// user custom override -> built-in release default. Never pairs the publisher's
        /// built-in secret with a different custom Client ID.
        /// </summary>
        public static (string ClientId, string? ClientSecret, bool UsingBuiltIn) ResolveGoogleCredentials(
            string? userClientId,
            string? userClientSecret,
            string? builtInClientId = null,
            string? builtInClientSecret = null)
        {
            string customId = (userClientId ?? string.Empty).Trim();
            string customSecret = (userClientSecret ?? string.Empty).Trim();
            string defaultId = (builtInClientId ?? BuiltInGoogleClientId).Trim();
            string defaultSecret = (builtInClientSecret ?? BuiltInGoogleClientSecret).Trim();

            if (!string.IsNullOrEmpty(customId))
            {
                return (customId, string.IsNullOrEmpty(customSecret) ? null : customSecret, false);
            }

            if (!string.IsNullOrEmpty(defaultId))
            {
                string effectiveSecret = !string.IsNullOrEmpty(customSecret) ? customSecret : defaultSecret;
                return (defaultId, string.IsNullOrEmpty(effectiveSecret) ? null : effectiveSecret, true);
            }

            return (string.Empty, string.IsNullOrEmpty(customSecret) ? null : customSecret, false);
        }

        public static (string ClientId, bool UsingBuiltIn) ResolveOutlookCredentials(
            string? userClientId,
            string? builtInClientId = null)
        {
            string customId = (userClientId ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(customId))
                return (customId, false);

            string defaultId = (builtInClientId ?? BuiltInOutlookClientId).Trim();
            return (defaultId, !string.IsNullOrEmpty(defaultId));
        }

        private static string ReadMetadata(string key)
        {
            try
            {
                var attrs = typeof(OAuthDefaults).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
                foreach (var attr in attrs)
                {
                    if (string.Equals(attr.Key, key, StringComparison.OrdinalIgnoreCase))
                        return (attr.Value ?? string.Empty).Trim();
                }
            }
            catch { }
            return string.Empty;
        }
    }
}
