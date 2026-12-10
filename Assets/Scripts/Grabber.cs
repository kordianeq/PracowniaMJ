using System;
using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

public class Grabber : MonoBehaviour
{
    public event Action<Chess> PieceDropped;

    [SerializeField] private Camera viewCamera;
    [SerializeField] private Transform handPivot;
    [SerializeField] private Transform restPosition;
    [SerializeField] private BoardMain board;
    [SerializeField] private LayerMask pieceLayers = ~0;
    [SerializeField, Min(0.1f)] private float grabDistance = 100f;
    [SerializeField, Min(0.01f)] private float handSpeed = 5f;
    [SerializeField, Min(0.01f)] private float boardHoverHeight = 0.25f;

    public bool CanGrabPieces { get; set; } = true;
    public bool IsBusy => isBusy || activePiece != null;

    private BoxCollider boardCollider;
    private Vector3 restWorldPosition;
    private Quaternion restWorldRotation;
    private Chess activePiece;
    private Rigidbody activeBody;
    private Transform originalParent;
    private bool originalIsKinematic;
    private bool originalUseGravity;
    private bool isBusy;

    private void Awake()
    {
        if (handPivot == null)
            handPivot = transform;

        if (viewCamera == null)
            viewCamera = Camera.main;

        if (board == null)
            board = FindAnyObjectByType<BoardMain>();

        if (board != null)
            boardCollider = board.GetComponent<BoxCollider>();

        restWorldPosition = restPosition != null ? restPosition.position : handPivot.position;
        restWorldRotation = restPosition != null ? restPosition.rotation : handPivot.rotation;
        handPivot.SetPositionAndRotation(restWorldPosition, restWorldRotation);

        if (viewCamera == null)
            Debug.LogError("Grabber needs a camera reference or a camera tagged MainCamera.", this);
        if (board == null || boardCollider == null)
            Debug.LogError("Grabber needs a BoardMain with a BoxCollider in the scene.", this);
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null)
            return;

        if (CanGrabPieces && !isBusy && activePiece == null && mouse.leftButton.wasPressedThisFrame)
            TryBeginGrab(mouse);

        if (activePiece != null && !isBusy)
        {
            UpdateBoardHover(mouse);
            if (mouse.leftButton.wasReleasedThisFrame)
                StartCoroutine(ReleasePiece());
        }
    }

    private void OnDisable()
    {
        RestoreActivePiece();
        isBusy = false;
    }

    private void TryBeginGrab(Mouse mouse)
    {
        if (viewCamera == null || board == null)
            return;

        Ray ray = viewCamera.ScreenPointToRay(mouse.position.ReadValue());
        if (!Physics.Raycast(ray, out RaycastHit hit, grabDistance, pieceLayers))
            return;

        Chess piece = hit.collider.GetComponentInParent<Chess>();
        if (piece == null || piece.transform == handPivot || handPivot.IsChildOf(piece.transform))
            return;

        Rigidbody body = piece.GetComponent<Rigidbody>();
        if (body == null)
        {
            Debug.LogError("A Chess piece needs a Rigidbody to be picked up.", piece);
            return;
        }

        activePiece = piece;
        activeBody = body;
        originalParent = piece.transform.parent;
        originalIsKinematic = body.isKinematic;
        originalUseGravity = body.useGravity;

        piece.OccupiedBoard?.RemovePiece(piece);
        piece.SetGrabbed(true);
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.useGravity = false;
        body.isKinematic = true;

        isBusy = true;
        StartCoroutine(ReachAndGrab(piece));
    }

    private IEnumerator ReachAndGrab(Chess piece)
    {
        yield return MoveHandTo(piece.transform.position);

        if (piece == null || activePiece != piece || Mouse.current == null ||
            !Mouse.current.leftButton.isPressed)
        {
            RestoreActivePiece();
            yield return MoveHandTo(restWorldPosition);
            handPivot.rotation = restWorldRotation;
            isBusy = false;
            yield break;
        }

        piece.transform.SetParent(handPivot, true);
        isBusy = false;
    }

    private void UpdateBoardHover(Mouse mouse)
    {
        if (boardCollider == null || viewCamera == null)
            return;

        Ray ray = viewCamera.ScreenPointToRay(mouse.position.ReadValue());
        if (!boardCollider.Raycast(ray, out RaycastHit hit, grabDistance))
            return;

        Vector3 boardUp = board.transform.up.normalized;
        if (Vector3.Dot(hit.normal, boardUp) < 0.5f)
            return;

        Vector3 hoverPosition = hit.point + hit.normal * boardHoverHeight;
        handPivot.position = Vector3.MoveTowards(
            handPivot.position,
            hoverPosition,
            handSpeed * Time.deltaTime);
    }

    private IEnumerator ReleasePiece()
    {
        isBusy = true;
        Chess droppedPiece = activePiece;
        RestoreActivePiece();
        yield return MoveHandTo(restWorldPosition);
        handPivot.rotation = restWorldRotation;
        isBusy = false;
        if (droppedPiece != null)
            PieceDropped?.Invoke(droppedPiece);
    }

    private IEnumerator MoveHandTo(Vector3 target)
    {
        while ((handPivot.position - target).sqrMagnitude > 0.0001f)
        {
            handPivot.position = Vector3.MoveTowards(
                handPivot.position,
                target,
                handSpeed * Time.deltaTime);
            yield return null;
        }

        handPivot.position = target;
    }

    private void RestoreActivePiece()
    {
        if (activePiece != null)
        {
            activePiece.SetGrabbed(false);
            activePiece.transform.SetParent(originalParent, true);
            if (activeBody != null)
            {
                activeBody.useGravity = originalUseGravity;
                activeBody.isKinematic = originalIsKinematic;
                activeBody.linearVelocity = Vector3.zero;
                activeBody.angularVelocity = Vector3.zero;
            }
        }

        activePiece = null;
        activeBody = null;
        originalParent = null;
    }
}
