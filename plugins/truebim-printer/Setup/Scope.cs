internal static class InstallScope {
    internal static bool Blocks(string current,string owner,int session,int? runningSession,string target,string version){
        bool same=string.IsNullOrEmpty(owner)?(!runningSession.HasValue||session==runningSession.Value):current==owner;
        return same&&(string.IsNullOrEmpty(version)||version==target);
    }
}

internal enum RestartAction { Ignore, Close, Uncertain }

internal static class RestartScope {
    // Closing a window is stricter than merely checking whether an update is safe.
    internal static RestartAction Decide(string current,string owner,int session,int? runningSession,string target,string version){
        if((runningSession.HasValue&&runningSession.Value!=session)
            ||(!string.IsNullOrEmpty(owner)&&!string.Equals(current,owner,System.StringComparison.OrdinalIgnoreCase))
            ||(!string.IsNullOrEmpty(version)&&version!=target))return RestartAction.Ignore;
        return runningSession==session&&!string.IsNullOrEmpty(current)
            &&string.Equals(current,owner,System.StringComparison.OrdinalIgnoreCase)&&version==target
            ?RestartAction.Close:RestartAction.Uncertain;
    }
}
