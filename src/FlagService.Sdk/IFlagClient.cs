namespace FlagService.Sdk;

/// <summary>
/// Provides lock-free, type-safe evaluation of feature flags and configuration entries
/// from an in-memory snapshot.
/// </summary>
public interface IFlagClient
{
    bool GetBool(string key, bool defaultValue = false);
    string GetString(string key, string defaultValue = "");
    int GetInt(string key, int defaultValue = 0);
    double GetDouble(string key, double defaultValue = 0d);
    T GetJson<T>(string key, T defaultValue);
}
