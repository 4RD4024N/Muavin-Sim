using UnityEngine;

// Each bus body's and car's own instrument cluster model (Assets/Models/busses/clusters/
// Cluster_<body>.glb, Assets/Models/cars/clusters/Cluster_<car>.glb) - and a car's centre console
// (Console_<car>.glb) - for InstrumentCluster and DashPanel at run time: kept in
// Resources/ClusterModels, filled in by the editor (DashModelsSetup). A bus body without one
// keeps the cluster its own model has (DashboardGauges).
public class ClusterModels : ScriptableObject
{
    [System.Serializable]
    public struct Entry
    {
        public string body;        // the bus model: Bus_Coach, Bus_Flagship...
        public GameObject cluster; // Cluster_<body>.glb
        public GameObject console; // Console_<body>.glb (a car's)
    }

    public Entry[] entries = new Entry[0];

    private static ClusterModels loaded;
    private static bool tried;

    public static GameObject For(string body) => Find(body).cluster;
    public static GameObject ConsoleFor(string body) => Find(body).console;

    private static Entry Find(string body)
    {
        if (!tried)
        {
            tried = true;
            loaded = Resources.Load<ClusterModels>("ClusterModels");
        }
        if (loaded != null)
        {
            foreach (Entry entry in loaded.entries)
            {
                if (entry.body == body)
                    return entry;
            }
        }
        return default;
    }
}
