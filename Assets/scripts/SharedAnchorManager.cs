
using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Collections;
using Unity.Netcode;

public class SharedAnchorManager : MonoBehaviour
{
    [Header("Anchor Settings")]
    [SerializeField] private GameObject anchorPrefab;

    private const string AnchorMessage = "SharedAnchorGroup";
    private const string ReadyMessage = "SharedAnchorReady";

    private OVRSpatialAnchor currentAnchor;
    private NetworkManager network;

    private bool isCreating;
    private bool handlersRegistered;
    private bool callbacksRegistered;
    private bool clientConnected;
    private bool readyMessageSent;

    private readonly HashSet<ulong> readyClients = new HashSet<ulong>();

    public bool AnchorCreated { get; private set; }
    public bool AnchorSaved { get; private set; }
    public bool AnchorShared { get; private set; }

    public string GroupUUID { get; private set; }

    // ==============================================
    // INITIALIZATION
    // ==============================================

    private void Update()
    {
        if (network == null)
            network = NetworkManager.Singleton;

        if (network == null)
            return;

        if (!callbacksRegistered)
        {
            network.OnClientConnectedCallback += OnClientConnected;
            network.OnClientDisconnectCallback += OnClientDisconnected;

            callbacksRegistered = true;

            Debug.Log("[SharedAnchor] NGO callbacks registered!");
        }

        // Wait until NGO is actually running.
        if (!network.IsListening)
            return;

        RegisterMessageHandlers();

        // Client tells host when its message handler is ready.
        TrySendReadyMessage();
    }

    private void RegisterMessageHandlers()
    {
        if (handlersRegistered)
            return;

        if (network == null || !network.IsListening)
            return;

        network.CustomMessagingManager.RegisterNamedMessageHandler(
            AnchorMessage,
            OnAnchorGroupReceived
        );

        network.CustomMessagingManager.RegisterNamedMessageHandler(
            ReadyMessage,
            OnClientReady
        );

        handlersRegistered = true;

        Debug.Log("[SharedAnchor] Message handlers registered!");
    }

    private void OnDestroy()
    {
        if (network == null)
            return;

        if (callbacksRegistered)
        {
            network.OnClientConnectedCallback -= OnClientConnected;
            network.OnClientDisconnectCallback -= OnClientDisconnected;
        }

        if (handlersRegistered && network.IsListening)
        {
            network.CustomMessagingManager.UnregisterNamedMessageHandler(
                AnchorMessage
            );

            network.CustomMessagingManager.UnregisterNamedMessageHandler(
                ReadyMessage
            );
        }
    }

    // ==============================================
    // CLIENT READY HANDSHAKE
    // ==============================================

    private void OnClientConnected(ulong clientId)
    {
        Debug.Log("[SharedAnchor] Client connected: " + clientId);

        if (network == null || network.IsServer)
            return;

        if (clientId == network.LocalClientId)
        {
            clientConnected = true;
            readyMessageSent = false;
        }
    }

    private void OnClientDisconnected(ulong clientId)
    {
        readyClients.Remove(clientId);

        if (network != null && clientId == network.LocalClientId)
        {
            clientConnected = false;
            readyMessageSent = false;
        }

        Debug.Log("[SharedAnchor] Client disconnected: " + clientId);
    }

    private void TrySendReadyMessage()
    {
        if (network == null || network.IsServer)
            return;

        if (!network.IsClient || !clientConnected)
            return;

        if (readyMessageSent || !handlersRegistered)
            return;

        using (FastBufferWriter writer =
               new FastBufferWriter(1, Allocator.Temp))
        {
            network.CustomMessagingManager.SendNamedMessage(
                ReadyMessage,
                NetworkManager.ServerClientId,
                writer,
                NetworkDelivery.Reliable
            );
        }

        readyMessageSent = true;

        Debug.Log("[SharedAnchor] Sent ready message to host!");
    }

    private void OnClientReady(
        ulong senderClientId,
        FastBufferReader reader)
    {
        if (network == null || !network.IsServer)
            return;

        Debug.Log(
            "[SharedAnchor] Client ready to receive anchor: " +
            senderClientId
        );

        readyClients.Add(senderClientId);

        // If the anchor already exists, send it immediately.
        if (AnchorShared)
        {
            SendGroupUUID(senderClientId);
        }
    }

    // ==============================================
    // CREATE ANCHOR
    // ==============================================

    public async void CreateAnchor()
    {
        Debug.Log("========== CREATE ANCHOR PRESSED ==========");

        network = NetworkManager.Singleton;

        if (network == null)
        {
            Debug.LogError("[SharedAnchor] NetworkManager missing!");
            return;
        }

        if (!network.IsHost)
        {
            Debug.LogError("[SharedAnchor] Only host can create anchors!");
            return;
        }

        if (isCreating)
        {
            Debug.LogWarning("[SharedAnchor] Already creating anchor!");
            return;
        }

        if (currentAnchor != null)
        {
            Debug.LogWarning("[SharedAnchor] Anchor already exists!");
            return;
        }

        if (anchorPrefab == null)
        {
            Debug.LogError("[SharedAnchor] Anchor prefab missing!");
            return;
        }

        Camera mainCamera = Camera.main;

        if (mainCamera == null)
        {
            Debug.LogError("[SharedAnchor] Main Camera missing!");
            return;
        }

        isCreating = true;

        AnchorCreated = false;
        AnchorSaved = false;
        AnchorShared = false;

        try
        {
            // CREATE

            Debug.Log("[SharedAnchor] Creating anchor...");

            GameObject anchorObject = Instantiate(
                anchorPrefab,
                mainCamera.transform.position,
                mainCamera.transform.rotation
            );

            currentAnchor = anchorObject.GetComponent<OVRSpatialAnchor>();

            if (currentAnchor == null)
            {
                Debug.LogError(
                    "[SharedAnchor] Missing OVRSpatialAnchor component!"
                );

                Destroy(anchorObject);
                return;
            }

            bool created = await currentAnchor.WhenCreatedAsync();

            Debug.Log("[SharedAnchor] Creation result: " + created);

            if (!created)
                return;

            // LOCALIZE

            bool localized = await currentAnchor.WhenLocalizedAsync();

            Debug.Log("[SharedAnchor] Localization result: " + localized);

            if (!localized)
                return;

            AnchorCreated = true;

            Debug.Log("[SharedAnchor] Anchor created and localized!");
            Debug.Log("[SharedAnchor] Anchor UUID: " + currentAnchor.Uuid);

            // SAVE

            Debug.Log("[SharedAnchor] Saving anchor...");

            var saveResult = await currentAnchor.SaveAnchorAsync();

            Debug.Log(
                "[SharedAnchor] Save result: " + saveResult.Status
            );

            if (!saveResult.Success)
            {
                Debug.LogError("[SharedAnchor] Saving failed!");
                return;
            }

            AnchorSaved = true;

            Debug.Log("[SharedAnchor] Anchor saved successfully!");

            // GENERATE GROUP UUID

            Guid groupGuid = Guid.NewGuid();
            GroupUUID = groupGuid.ToString();

            Debug.Log(
                "[SharedAnchor] GROUP UUID GENERATED: " + GroupUUID
            );

            // SHARE

            Debug.Log("[SharedAnchor] Sharing anchor...");

            var shareResult = await currentAnchor.ShareAsync(groupGuid);

            Debug.Log(
                "[SharedAnchor] Share result: " + shareResult.Status
            );

            if (!shareResult.Success)
            {
                Debug.LogError(
                    "[SharedAnchor] Sharing failed: " +
                    shareResult.Status
                );

                return;
            }

            AnchorShared = true;

            Debug.Log("[SharedAnchor] ANCHOR SHARED SUCCESSFULLY!");

            // SEND TO CLIENTS THAT COMPLETED THE HANDSHAKE

            SendGroupUUIDToReadyClients();
        }
        catch (Exception e)
        {
            Debug.LogError(
                "[SharedAnchor] EXCEPTION: " + e
            );
        }
        finally
        {
            isCreating = false;
        }
    }

    // ==============================================
    // SEND UUID TO READY CLIENTS
    // ==============================================

    private void SendGroupUUIDToReadyClients()
    {
        if (network == null || !network.IsServer)
            return;

        Debug.Log(
            "[SharedAnchor] Sending UUID to ready clients..."
        );

        foreach (ulong clientId in readyClients)
        {
            SendGroupUUID(clientId);
        }
    }

    private void SendGroupUUID(ulong clientId)
    {
        if (!AnchorShared || string.IsNullOrEmpty(GroupUUID))
        {
            Debug.LogError("[SharedAnchor] No shared group UUID!");
            return;
        }

        if (!network.ConnectedClients.ContainsKey(clientId))
            return;

        using (FastBufferWriter writer =
               new FastBufferWriter(128, Allocator.Temp))
        {
            writer.WriteValueSafe(GroupUUID);

            network.CustomMessagingManager.SendNamedMessage(
                AnchorMessage,
                clientId,
                writer,
                NetworkDelivery.Reliable
            );
        }

        Debug.Log(
            "[SharedAnchor] Group UUID sent to client: " + clientId
        );
    }

    // ==============================================
    // RECEIVE UUID ON CLIENT
    // ==============================================

    private void OnAnchorGroupReceived(
        ulong senderClientId,
        FastBufferReader reader)
    {
        if (senderClientId != NetworkManager.ServerClientId)
        {
            Debug.LogWarning(
                "[SharedAnchor] Ignored UUID from non-host!"
            );

            return;
        }

        reader.ReadValueSafe(out string receivedUUID);

        GroupUUID = receivedUUID;

        Debug.Log(
            "[SharedAnchor] RECEIVED GROUP UUID: " + GroupUUID
        );

        // Client anchor loading comes next.
    }

    // ==============================================
    // GET CURRENT ANCHOR
    // ==============================================

    public OVRSpatialAnchor GetAnchor()
    {
        return currentAnchor;
    }
}
