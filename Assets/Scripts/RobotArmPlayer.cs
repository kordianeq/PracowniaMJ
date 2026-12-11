using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public enum RobotArmMode
{
    AfterPlayerMove,
    RandomInterval
}

[DefaultExecutionOrder(10000)]
public class RobotArmPlayer : MonoBehaviour
{
    [SerializeField] private RobotArmMode mode;
    [SerializeField] private BoardMain board;
    [SerializeField] private Grabber playerGrabber;
    [SerializeField] private Transform handPivot;
    [SerializeField] private Transform restPosition;
    [SerializeField, Min(0.01f)] private float handSpeed = 4f;
    [SerializeField, Min(0.01f)] private float hoverHeight = 0.25f;
    [SerializeField, Min(0.1f)] private float minimumIntervalSeconds = 5f;
    [SerializeField, Min(0.1f)] private float maximumIntervalSeconds = 12f;
    [SerializeField, Min(0.01f)] private float returnToRestDuration = 0.6f;
    [SerializeField] private Transform armStartBone;
    [SerializeField] private Transform armEndBone;
    [SerializeField] private Transform armRailRoot;
    [SerializeField] private Transform ikTargetPivot;

    private Vector3 restWorldPosition;
    private Quaternion restWorldRotation;
    private Chess activePiece;
    private Rigidbody activeBody;
    private Transform originalParent;
    private bool originalIsKinematic;
    private bool originalUseGravity;
    private bool isMoving;
    private bool isPositioningRail;
    private bool waitingForPlayerLanding;
    private bool hasPlannedMove;
    private bool hasGrabPermissionSnapshot;
    private bool originalCanGrabPieces;
    private Chess plannedPiece;
    private Vector2Int plannedDestination;
    private Coroutine timedMoveRoutine;
    private Transform armBendBone;
    private Transform[] armBoneChain;
    private Vector3[] initialArmLocalPositions;
    private Quaternion[] initialArmLocalRotations;
    private Vector3 worldRailAxis;
    private Vector3 restBendDirection;
    private Vector3 initialRailLocalPosition;
    private Quaternion initialRailLocalRotation;
    private float firstArmLength;
    private float secondArmLength;
    private float restReturnProgress;
    private bool planarIkConfigured;
    private bool planarIkReady;
    private bool armPoseCaptured;

    private void Awake()
    {
        if (board == null)
            board = FindAnyObjectByType<BoardMain>();
        if (playerGrabber == null)
            playerGrabber = FindAnyObjectByType<Grabber>();
        if (handPivot == null)
            handPivot = transform;

        restWorldPosition = restPosition != null ? restPosition.position : handPivot.position;
        restWorldRotation = restPosition != null ? restPosition.rotation : handPivot.rotation;
        Vector3 handOffset = restWorldPosition - handPivot.position;
        handPivot.SetPositionAndRotation(restWorldPosition, restWorldRotation);
        if (ikTargetPivot != null && ikTargetPivot != handPivot)
            ikTargetPivot.position += handOffset;
        ConfigurePlanarIk();
        if (planarIkConfigured)
            CaptureInitialArmPose();

        if (board == null)
            Debug.LogError("RobotArmPlayer needs a BoardMain in the scene.", this);
    }

    private void OnEnable()
    {
        if (mode == RobotArmMode.AfterPlayerMove)
        {
            if (playerGrabber == null)
            {
                Debug.LogError("AfterPlayerMove mode needs a player Grabber in the scene.", this);
                return;
            }

            playerGrabber.PieceDropped += OnPlayerPieceDropped;
        }
        else
        {
            timedMoveRoutine = StartCoroutine(TimedMoveLoop());
        }
    }

    private void OnDisable()
    {
        if (playerGrabber != null)
            playerGrabber.PieceDropped -= OnPlayerPieceDropped;

        if (timedMoveRoutine != null)
        {
            StopCoroutine(timedMoveRoutine);
            timedMoveRoutine = null;
        }

        RestoreActivePiece();
        UnlockPlayerGrabber();
        waitingForPlayerLanding = false;
        isMoving = false;
        isPositioningRail = false;
        ClearPlannedMove();
        RestoreArmPoseImmediately();

        if (handPivot != null)
        {
            SetHandPivotPosition(restWorldPosition);
            handPivot.SetPositionAndRotation(restWorldPosition, restWorldRotation);
        }
    }

    private void OnValidate()
    {
        minimumIntervalSeconds = Mathf.Max(0.1f, minimumIntervalSeconds);
        maximumIntervalSeconds = Mathf.Max(0.1f, maximumIntervalSeconds);
        returnToRestDuration = Mathf.Max(0.01f, returnToRestDuration);
        if (maximumIntervalSeconds < minimumIntervalSeconds)
        {
            float previousMinimum = minimumIntervalSeconds;
            minimumIntervalSeconds = maximumIntervalSeconds;
            maximumIntervalSeconds = previousMinimum;
        }
    }

    private void LateUpdate()
    {
        if (!planarIkReady)
            return;

        if (isMoving)
        {
            restReturnProgress = 0f;
            if (isPositioningRail)
                return;

            SolvePlanarIk();
        }
        else
        {
            restReturnProgress = Mathf.Min(1f, restReturnProgress + Time.deltaTime / returnToRestDuration);
            BlendArmToInitialPose(Mathf.SmoothStep(0f, 1f, restReturnProgress));
        }
    }

    private void ConfigurePlanarIk()
    {
        if (armStartBone == null && armEndBone == null)
            return;

        if (armStartBone == null || armEndBone == null)
        {
            Debug.LogError("Planar arm IK needs both a start bone and an end bone.", this);
            return;
        }

        if (ikTargetPivot == null)
            ikTargetPivot = handPivot;
        if (armRailRoot == null)
            armRailRoot = armStartBone.parent != null ? armStartBone.parent : armStartBone;

        if (ikTargetPivot == null || ikTargetPivot == armRailRoot ||
            ikTargetPivot.IsChildOf(armRailRoot))
        {
            Debug.LogError("The IK target pivot must be separate from the moving arm rail root.", this);
            return;
        }

        worldRailAxis = armRailRoot.right.normalized;
        if (worldRailAxis.sqrMagnitude < 0.0001f)
        {
            Debug.LogError("The arm rail's local X axis must be a non-zero direction.", this);
            return;
        }

        List<Transform> boneChain = new List<Transform>();
        Transform currentBone = armEndBone;
        while (currentBone != null && currentBone != armStartBone)
        {
            boneChain.Add(currentBone);
            currentBone = currentBone.parent;
        }

        if (currentBone != armStartBone)
        {
            Debug.LogError("The end bone must be a descendant of the start bone.", this);
            return;
        }

        boneChain.Add(armStartBone);
        boneChain.Reverse();
        if (boneChain.Count < 3)
        {
            Debug.LogError("Planar arm IK needs at least one bend joint between the start and end bones.", this);
            return;
        }

        armBoneChain = boneChain.ToArray();
        float chainLength = 0f;
        for (int i = 1; i < boneChain.Count; i++)
            chainLength += Vector3.Distance(boneChain[i - 1].position, boneChain[i].position);

        float lengthToMiddle = 0f;
        float closestMiddleDistance = float.PositiveInfinity;
        for (int i = 1; i < boneChain.Count - 1; i++)
        {
            lengthToMiddle += Vector3.Distance(boneChain[i - 1].position, boneChain[i].position);
            float distanceFromHalfway = Mathf.Abs(lengthToMiddle - chainLength * 0.5f);
            if (distanceFromHalfway < closestMiddleDistance)
            {
                closestMiddleDistance = distanceFromHalfway;
                armBendBone = boneChain[i];
            }
        }

        planarIkConfigured = true;
    }

    private void CaptureInitialArmPose()
    {
        initialArmLocalPositions = new Vector3[armBoneChain.Length];
        initialArmLocalRotations = new Quaternion[armBoneChain.Length];
        for (int i = 0; i < armBoneChain.Length; i++)
        {
            initialArmLocalPositions[i] = armBoneChain[i].localPosition;
            initialArmLocalRotations[i] = armBoneChain[i].localRotation;
        }

        initialRailLocalPosition = armRailRoot.localPosition;
        initialRailLocalRotation = armRailRoot.localRotation;
        firstArmLength = Vector3.Distance(armStartBone.position, armBendBone.position);
        secondArmLength = Vector3.Distance(armBendBone.position, armEndBone.position);
        if (firstArmLength < 0.0001f || secondArmLength < 0.0001f)
        {
            Debug.LogError("The arm's start, bend, and end bones must have non-zero spacing.", this);
            planarIkConfigured = false;
            return;
        }

        restBendDirection = Vector3.ProjectOnPlane(
            armBendBone.position - armStartBone.position,
            worldRailAxis).normalized;
        if (restBendDirection.sqrMagnitude < 0.0001f)
        {
            Debug.LogError("The arm bend must be perpendicular to its rail axis.", this);
            planarIkConfigured = false;
            return;
        }

        float outOfPlane = Mathf.Abs(Vector3.Dot(
            armBendBone.position - armStartBone.position,
            worldRailAxis)) + Mathf.Abs(Vector3.Dot(
            armEndBone.position - armBendBone.position,
            worldRailAxis));
        if (outOfPlane > 0.01f)
            Debug.LogWarning("The arm bones should start in a plane perpendicular to the rail axis.", this);

        armPoseCaptured = true;
        planarIkReady = true;
        restReturnProgress = 1f;
    }

    private void SolvePlanarIk()
    {
        armRailRoot.localRotation = initialRailLocalRotation;

        Vector3 startPosition = armStartBone.position;
        Vector3 targetVector = Vector3.ProjectOnPlane(
            ikTargetPivot.position - startPosition,
            worldRailAxis);
        float targetDistance = targetVector.magnitude;
        if (targetDistance < 0.0001f)
            return;

        float minimumReach = Mathf.Abs(firstArmLength - secondArmLength) + 0.0001f;
        float maximumReach = firstArmLength + secondArmLength - 0.0001f;
        float reachableDistance = Mathf.Clamp(targetDistance, minimumReach, maximumReach);
        Vector3 targetDirection = targetVector / targetDistance;
        Vector3 bendDirection = Vector3.Cross(worldRailAxis, targetDirection).normalized;
        if (Vector3.Dot(bendDirection, restBendDirection) < 0f)
            bendDirection = -bendDirection;

        float distanceAlongTarget = (firstArmLength * firstArmLength +
                                     reachableDistance * reachableDistance -
                                     secondArmLength * secondArmLength) /
                                    (2f * reachableDistance);
        float distanceAlongBend = Mathf.Sqrt(Mathf.Max(
            0f,
            firstArmLength * firstArmLength - distanceAlongTarget * distanceAlongTarget));
        Vector3 desiredBendPosition = startPosition +
                                     targetDirection * distanceAlongTarget +
                                     bendDirection * distanceAlongBend;
        RotateBoneInArmPlane(
            armStartBone,
            armBendBone.position - startPosition,
            desiredBendPosition - startPosition);

        Vector3 reachableTarget = startPosition + targetDirection * reachableDistance;
        RotateBoneInArmPlane(
            armBendBone,
            armEndBone.position - armBendBone.position,
            reachableTarget - armBendBone.position);
    }

    private void BlendArmToInitialPose(float blend)
    {
        armRailRoot.localPosition = Vector3.Lerp(
            armRailRoot.localPosition,
            initialRailLocalPosition,
            blend);
        armRailRoot.localRotation = Quaternion.Slerp(
            armRailRoot.localRotation,
            initialRailLocalRotation,
            blend);

        for (int i = 0; i < armBoneChain.Length; i++)
        {
            armBoneChain[i].localPosition = Vector3.Lerp(
                armBoneChain[i].localPosition,
                initialArmLocalPositions[i],
                blend);
            armBoneChain[i].localRotation = Quaternion.Slerp(
                armBoneChain[i].localRotation,
                initialArmLocalRotations[i],
                blend);
        }
    }

    private void RestoreArmPoseImmediately()
    {
        if (!armPoseCaptured)
            return;

        armRailRoot.localPosition = initialRailLocalPosition;
        armRailRoot.localRotation = initialRailLocalRotation;
        for (int i = 0; i < armBoneChain.Length; i++)
        {
            armBoneChain[i].localPosition = initialArmLocalPositions[i];
            armBoneChain[i].localRotation = initialArmLocalRotations[i];
        }

        restReturnProgress = 1f;
    }

    private void RotateBoneInArmPlane(Transform bone, Vector3 currentDirection, Vector3 desiredDirection)
    {
        Vector3 currentInPlane = Vector3.ProjectOnPlane(currentDirection, worldRailAxis);
        Vector3 desiredInPlane = Vector3.ProjectOnPlane(desiredDirection, worldRailAxis);
        if (currentInPlane.sqrMagnitude < 0.0001f || desiredInPlane.sqrMagnitude < 0.0001f)
            return;

        float angle = Vector3.SignedAngle(currentInPlane, desiredInPlane, worldRailAxis);
        bone.rotation = Quaternion.AngleAxis(angle, worldRailAxis) * bone.rotation;
    }

    private void OnPlayerPieceDropped(Chess piece)
    {
        if (mode != RobotArmMode.AfterPlayerMove || waitingForPlayerLanding ||
            isMoving || piece == null || piece.Side != ChessSide.White)
        {
            return;
        }

        waitingForPlayerLanding = true;
        LockPlayerGrabber();
        StartCoroutine(WaitForPlayerPieceToLand(piece));
    }

    private IEnumerator WaitForPlayerPieceToLand(Chess piece)
    {
        float elapsed = 0f;
        while (piece != null && piece.OccupiedBoard != board && elapsed < 3f)
        {
            yield return new WaitForFixedUpdate();
            elapsed += Time.fixedDeltaTime;
        }

        waitingForPlayerLanding = false;
        if (piece == null || piece.OccupiedBoard != board)
        {
            Debug.LogWarning("The player's dropped piece did not land on the board; the robot move was skipped.", this);
            UnlockPlayerGrabber();
            yield break;
        }

        while (playerGrabber != null && playerGrabber.IsBusy)
            yield return null;

        StartRandomMove();
    }

    private IEnumerator TimedMoveLoop()
    {
        while (mode == RobotArmMode.RandomInterval)
        {
            yield return new WaitForSeconds(Random.Range(minimumIntervalSeconds, maximumIntervalSeconds));

            if (mode != RobotArmMode.RandomInterval)
                yield break;
            if (playerGrabber != null && playerGrabber.IsBusy)
                continue;

            StartRandomMove();
            while (isMoving)
                yield return null;
        }
    }

    private void StartRandomMove()
    {
        if (isMoving || board == null || playerGrabber != null && playerGrabber.IsBusy)
        {
            UnlockPlayerGrabber();
            return;
        }

        if (!TryChooseMove(out Chess piece, out Vector2Int destination))
        {
            UnlockPlayerGrabber();
            return;
        }

        LockPlayerGrabber();
        isMoving = true;
        isPositioningRail = false;
        plannedPiece = piece;
        plannedDestination = destination;
        hasPlannedMove = true;
        StartCoroutine(MovePiece(piece, destination));
    }

    private bool TryChooseMove(out Chess piece, out Vector2Int destination)
    {
        List<Chess> blackPieces = new List<Chess>();
        List<Vector2Int> emptyTiles = new List<Vector2Int>();

        for (int column = 0; column < board.Columns; column++)
        {
            for (int row = 0; row < board.Rows; row++)
            {
                Chess occupant = board.GetPieceAt(column, row);
                if (occupant == null)
                    emptyTiles.Add(new Vector2Int(column, row));
                else if (occupant.Side == ChessSide.Black && !occupant.IsGrabbed)
                    blackPieces.Add(occupant);
            }
        }

        if (blackPieces.Count == 0 || emptyTiles.Count == 0)
        {
            Debug.LogWarning("RobotArmPlayer needs at least one black piece and one empty tile to move.", this);
            piece = null;
            destination = default;
            return false;
        }

        piece = blackPieces[Random.Range(0, blackPieces.Count)];
        destination = emptyTiles[Random.Range(0, emptyTiles.Count)];
        return true;
    }

    private IEnumerator MovePiece(Chess piece, Vector2Int destination)
    {
        Rigidbody body = piece.GetComponent<Rigidbody>();
        if (body == null)
        {
            Debug.LogError("The selected black chess piece has no Rigidbody.", piece);
            FinishMove();
            yield break;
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

        yield return MoveRailTo(piece.transform.position);
        yield return MoveHandTo(piece.transform.position);
        if (piece == null || activePiece != piece)
        {
            FinishMove();
            yield break;
        }

        piece.transform.SetParent(handPivot, true);
        Vector3 hoverPosition = handPivot.position +
                                board.transform.up.normalized * hoverHeight;
        yield return MoveHandTo(hoverPosition);

        Vector3 destinationPosition = board.GetTileCenterWorld(destination, hoverHeight);
        yield return MoveRailTo(destinationPosition);
        yield return MoveHandTo(destinationPosition);

        RestoreActivePiece();
        yield return MoveRailTo(restWorldPosition);
        yield return MoveHandTo(restWorldPosition);
        handPivot.rotation = restWorldRotation;
        FinishMove();
    }

    private IEnumerator MoveRailTo(Vector3 targetPosition)
    {
        if (!planarIkReady)
            yield break;

        isPositioningRail = true;
        Vector3 railTargetPosition = armRailRoot.position + worldRailAxis *
            Vector3.Dot(targetPosition - armStartBone.position, worldRailAxis);
        Vector3 railStartPosition = armRailRoot.position;
        Vector3 handStartPosition = handPivot.position;
        float railDistance = Vector3.Distance(railStartPosition, railTargetPosition);
        float duration = railDistance * 1.5f / Mathf.Max(0.01f, handSpeed);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed = Mathf.Min(elapsed + Time.deltaTime, duration);
            float progress = Mathf.SmoothStep(0f, 1f, elapsed / duration);
            armRailRoot.position = Vector3.Lerp(
                railStartPosition,
                railTargetPosition,
                progress);
            SetHandPivotPosition(
                handStartPosition + (armRailRoot.position - railStartPosition));
            yield return null;
        }

        armRailRoot.position = railTargetPosition;
        SetHandPivotPosition(handStartPosition + (railTargetPosition - railStartPosition));
        isPositioningRail = false;
    }

    private IEnumerator MoveHandTo(Vector3 target)
    {
        Vector3 startPosition = handPivot.position;
        float distance = Vector3.Distance(startPosition, target);
        float duration = distance * 1.5f / Mathf.Max(0.01f, handSpeed);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed = Mathf.Min(elapsed + Time.deltaTime, duration);
            float progress = Mathf.SmoothStep(0f, 1f, elapsed / duration);
            SetHandPivotPosition(Vector3.Lerp(startPosition, target, progress));
            yield return null;
        }

        SetHandPivotPosition(target);
    }

    private void SetHandPivotPosition(Vector3 position)
    {
        Vector3 handDelta = position - handPivot.position;
        handPivot.position = position;
        if (ikTargetPivot != null && ikTargetPivot != handPivot)
            ikTargetPivot.position += handDelta;
    }

    private void OnDrawGizmos()
    {
        if (!hasPlannedMove || board == null)
            return;

        Color previousColor = Gizmos.color;
        Matrix4x4 previousMatrix = Gizmos.matrix;
        Vector3 destination = board.GetTileCenterWorld(plannedDestination, hoverHeight);

        Gizmos.color = Color.green;
        if (plannedPiece != null)
            Gizmos.DrawLine(plannedPiece.transform.position, destination);
        if (handPivot != null)
            Gizmos.DrawLine(handPivot.position, destination);
        Gizmos.DrawSphere(destination, 0.08f);

        Vector2 tileSize = board.TileSizeLocal;
        Vector3 tileCenter = board.GetTileCenterLocal(plannedDestination);
        tileCenter.y += 0.01f;
        Gizmos.matrix = board.transform.localToWorldMatrix;
        Gizmos.DrawWireCube(tileCenter, new Vector3(tileSize.x, 0.02f, tileSize.y));

        Gizmos.matrix = previousMatrix;
        Gizmos.color = previousColor;
    }

    private void FinishMove()
    {
        isMoving = false;
        isPositioningRail = false;
        ClearPlannedMove();
        UnlockPlayerGrabber();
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

    private void LockPlayerGrabber()
    {
        if (playerGrabber == null || hasGrabPermissionSnapshot)
            return;

        originalCanGrabPieces = playerGrabber.CanGrabPieces;
        hasGrabPermissionSnapshot = true;
        playerGrabber.CanGrabPieces = false;
    }

    private void UnlockPlayerGrabber()
    {
        if (playerGrabber == null || !hasGrabPermissionSnapshot)
            return;

        playerGrabber.CanGrabPieces = originalCanGrabPieces;
        hasGrabPermissionSnapshot = false;
    }

    private void ClearPlannedMove()
    {
        hasPlannedMove = false;
        plannedPiece = null;
    }
}
