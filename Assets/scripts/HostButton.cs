
using UnityEngine;
using Unity.Netcode;

public class HostButton : MonoBehaviour
{
    public void StartHosting()
    {
        NetworkManager.Singleton.StartHost();
    }

    public void StartClient()
    {
        NetworkManager.Singleton.StartClient();
    }
}
