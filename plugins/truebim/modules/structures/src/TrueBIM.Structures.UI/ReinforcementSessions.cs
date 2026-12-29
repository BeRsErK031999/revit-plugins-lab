using System.Collections.Generic;

namespace TrueBIM
{
    // Called on the Revit UI thread. Document.GetHashCode() identifies one
    // opening of a file. DocumentId only links the two close notifications.
    public sealed class ReinforcementSessions<T> where T : class, new()
    {
        readonly Dictionary<int,T> documents = new Dictionary<int,T>();
        readonly Dictionary<int,int> closing = new Dictionary<int,int>();

        public T For(int documentKey)
        {
            if (!documents.ContainsKey(documentKey)) documents.Add(documentKey, new T());
            return documents[documentKey];
        }

        public void Closing(int eventId, int documentKey)
        {
            if (documents.ContainsKey(documentKey)) closing[eventId] = documentKey;
        }

        public void Closed(int eventId, bool succeeded)
        {
            int key;
            if (!closing.TryGetValue(eventId, out key)) return;
            closing.Remove(eventId);
            if (succeeded) documents.Remove(key);
        }

        public void Clear()
        {
            closing.Clear();
            documents.Clear();
        }
    }
}
