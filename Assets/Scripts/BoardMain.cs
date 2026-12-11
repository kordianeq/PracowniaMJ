using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

[RequireComponent(typeof(BoxCollider), typeof(Rigidbody))]
public class BoardMain : MonoBehaviour
{
    [SerializeField, Min(1)] private int columns = 8;
    [SerializeField, Min(1)] private int rows = 8;
    [SerializeField] private Camera dragCamera;
    [SerializeField] private GameObject checkerboardTarget;
    [SerializeField] private Color lightSquareColor = new Color(0.82f, 0.82f, 0.82f);
    [SerializeField] private Color darkSquareColor = new Color(0.16f, 0.2f, 0.24f);
    [SerializeField, Min(0f)] private float checkerboardSurfaceOffset = 0.005f;
    [SerializeField, Min(0.1f)] private float dragRayDistance = 200f;
    [SerializeField, Min(0f)] private float dragSpring = 25f;
    [SerializeField, Min(0f)] private float dragDamping = 8f;
    [SerializeField, Min(0.1f)] private float maximumDragForce = 60f;

    private BoxCollider boardCollider;
    private Rigidbody boardBody;
    private Chess[,] occupiedTiles;
    private Plane dragPlane;
    private Vector3 localDragAnchor;
    private Vector3 dragTarget;
    private bool isDragging;
    private GameObject checkerboardOverlay;
    private Mesh checkerboardMesh;
    private Material lightSquareMaterial;
    private Material darkSquareMaterial;

    public int Columns => columns;
    public int Rows => rows;

    private void Awake()
    {
        boardCollider = GetComponent<BoxCollider>();
        boardBody = GetComponent<Rigidbody>();
        boardBody.isKinematic = false;
        boardBody.useGravity = true;
        InitializeTiles();
        GenerateCheckerboard();

        if (dragCamera == null)
            dragCamera = Camera.main;
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null)
        {
            isDragging = false;
            return;
        }

        if (mouse.leftButton.wasPressedThisFrame)
            TryStartDrag(mouse);

        if (!isDragging)
            return;

        if (mouse.leftButton.wasReleasedThisFrame || !mouse.leftButton.isPressed)
        {
            isDragging = false;
            return;
        }

        if (dragCamera == null)
        {
            isDragging = false;
            return;
        }

        Ray ray = dragCamera.ScreenPointToRay(mouse.position.ReadValue());
        if (dragPlane.Raycast(ray, out float distance))
            dragTarget = ray.GetPoint(distance);
    }

    private void FixedUpdate()
    {
        if (!isDragging || boardBody == null || boardBody.isKinematic)
            return;

        Vector3 worldAnchor = transform.TransformPoint(localDragAnchor);
        Vector3 displacement = dragTarget - worldAnchor;
        Vector3 springForce = displacement * dragSpring -
                              boardBody.GetPointVelocity(worldAnchor) * dragDamping;
        springForce = Vector3.ClampMagnitude(springForce, maximumDragForce);
        boardBody.AddForceAtPosition(springForce, worldAnchor, ForceMode.Force);
    }

    private void OnDisable()
    {
        isDragging = false;
    }

    private void OnDestroy()
    {
        if (checkerboardOverlay != null)
            Destroy(checkerboardOverlay);
        if (checkerboardMesh != null)
            Destroy(checkerboardMesh);
        if (lightSquareMaterial != null)
            Destroy(lightSquareMaterial);
        if (darkSquareMaterial != null)
            Destroy(darkSquareMaterial);
    }

    private void OnValidate()
    {
        columns = Mathf.Max(1, columns);
        rows = Mathf.Max(1, rows);
        dragRayDistance = Mathf.Max(0.1f, dragRayDistance);
        dragSpring = Mathf.Max(0f, dragSpring);
        dragDamping = Mathf.Max(0f, dragDamping);
        maximumDragForce = Mathf.Max(0.1f, maximumDragForce);
        checkerboardSurfaceOffset = Mathf.Max(0f, checkerboardSurfaceOffset);
    }

    public bool TryGetTile(Vector3 worldPosition, out Vector2Int tile)
    {
        BoxCollider collider = GetBoardCollider();
        if (collider == null || collider.size.x <= 0f || collider.size.z <= 0f)
        {
            tile = default;
            return false;
        }

        Vector3 localPosition = transform.InverseTransformPoint(worldPosition);
        Vector3 boundsMin = collider.center - collider.size * 0.5f;
        Vector3 boundsMax = collider.center + collider.size * 0.5f;
        float tileWidth = collider.size.x / columns;
        float tileDepth = collider.size.z / rows;

        int column = Mathf.FloorToInt((localPosition.x - boundsMin.x) / tileWidth);
        int row = Mathf.FloorToInt((localPosition.z - boundsMin.z) / tileDepth);

        tile = new Vector2Int(column, row);
        return localPosition.x >= boundsMin.x && localPosition.x < boundsMax.x &&
               localPosition.z >= boundsMin.z && localPosition.z < boundsMax.z &&
               IsInsideBoard(tile);
    }

    public Vector2 TileSizeLocal
    {
        get
        {
            BoxCollider collider = GetBoardCollider();
            return new Vector2(collider.size.x / columns, collider.size.z / rows);
        }
    }

    public Vector3 GetTileCenterLocal(Vector2Int tile)
    {
        if (!IsInsideBoard(tile))
            throw new ArgumentOutOfRangeException(nameof(tile), "The requested tile is outside the board.");

        BoxCollider collider = GetBoardCollider();
        Vector3 boundsMin = collider.center - collider.size * 0.5f;
        return new Vector3(
            boundsMin.x + (tile.x + 0.5f) * collider.size.x / columns,
            collider.center.y + collider.size.y * 0.5f,
            boundsMin.z + (tile.y + 0.5f) * collider.size.z / rows);
    }

    public Vector3 GetTileCenterWorld(Vector2Int tile, float heightAboveSurface = 0f)
    {
        return transform.TransformPoint(GetTileCenterLocal(tile)) +
               transform.up.normalized * heightAboveSurface;
    }

    public Chess GetPieceAt(int column, int row)
    {
        if (column < 0 || column >= columns)
            throw new ArgumentOutOfRangeException(nameof(column), "The requested tile is outside the board.");
        if (row < 0 || row >= rows)
            throw new ArgumentOutOfRangeException(nameof(row), "The requested tile is outside the board.");

        return occupiedTiles[column, row];
    }

    private void OnCollisionStay(Collision collision)
    {
        Chess piece = collision.collider.GetComponentInParent<Chess>();
        if (piece == null)
            return;

        if (piece.IsGrabbed)
            RemovePiece(piece);
        else if (IsTouchingTop(collision))
            UpdatePieceTile(piece);
        else
            RemovePiece(piece);
    }

    private void OnCollisionExit(Collision collision)
    {
        Chess piece = collision.collider.GetComponentInParent<Chess>();
        if (piece != null)
            RemovePiece(piece);
    }

    private void OnDrawGizmos()
    {
        BoxCollider collider = GetBoardCollider();
        if (collider == null || collider.size.x <= 0f || collider.size.z <= 0f)
            return;

        Matrix4x4 previousMatrix = Gizmos.matrix;
        Color previousColor = Gizmos.color;
        Gizmos.matrix = transform.localToWorldMatrix;

        Vector3 boundsMin = collider.center - collider.size * 0.5f;
        Vector3 boundsMax = collider.center + collider.size * 0.5f;
        float tileWidth = collider.size.x / columns;
        float tileDepth = collider.size.z / rows;
        float top = boundsMax.y + 0.01f;
        float markerHeight = Mathf.Max(0.005f, Mathf.Min(tileWidth, tileDepth) * 0.02f);

        for (int column = 0; column < columns; column++)
        {
            for (int row = 0; row < rows; row++)
            {
                Chess piece = GetPieceAtForGizmo(column, row);
                if (piece == null)
                    Gizmos.color = (column + row) % 2 == 0
                        ? new Color(0.25f, 0.65f, 0.75f, 0.35f)
                        : new Color(0.15f, 0.4f, 0.5f, 0.35f);
                else
                    Gizmos.color = piece.Side == ChessSide.White
                        ? new Color(0.2f, 1f, 0.35f, 0.8f)
                        : new Color(1f, 0.25f, 0.2f, 0.8f);

                Vector3 tileCenter = new Vector3(
                    boundsMin.x + (column + 0.5f) * tileWidth,
                    top,
                    boundsMin.z + (row + 0.5f) * tileDepth);
                Gizmos.DrawCube(tileCenter, new Vector3(tileWidth, markerHeight, tileDepth));
            }
        }

        Gizmos.color = Color.yellow;
        for (int column = 0; column <= columns; column++)
        {
            float x = boundsMin.x + column * tileWidth;
            Gizmos.DrawLine(
                new Vector3(x, top, boundsMin.z),
                new Vector3(x, top, boundsMax.z));
        }

        for (int row = 0; row <= rows; row++)
        {
            float z = boundsMin.z + row * tileDepth;
            Gizmos.DrawLine(
                new Vector3(boundsMin.x, top, z),
                new Vector3(boundsMax.x, top, z));
        }

        if (isDragging)
        {
            Vector3 worldAnchor = transform.TransformPoint(localDragAnchor);
            Gizmos.matrix = Matrix4x4.identity;
            Gizmos.color = Color.cyan;
            Gizmos.DrawLine(worldAnchor, dragTarget);
            Gizmos.DrawSphere(worldAnchor, 0.06f);
            Gizmos.DrawSphere(dragTarget, 0.08f);
        }

        Gizmos.matrix = previousMatrix;
        Gizmos.color = previousColor;
    }

    private void TryStartDrag(Mouse mouse)
    {
        if (dragCamera == null)
        {
            Debug.LogError("BoardMain needs a camera reference or a camera tagged MainCamera to drag the board.", this);
            return;
        }

        Ray ray = dragCamera.ScreenPointToRay(mouse.position.ReadValue());
        if (!Physics.Raycast(ray, out RaycastHit hit, dragRayDistance) || hit.collider != boardCollider)
            return;

        localDragAnchor = transform.InverseTransformPoint(hit.point);
        dragTarget = hit.point;
        dragPlane = new Plane(ray.direction, hit.point);
        isDragging = true;
    }

    private BoxCollider GetBoardCollider()
    {
        if (boardCollider == null)
            boardCollider = GetComponent<BoxCollider>();
        return boardCollider;
    }

    private void InitializeTiles()
    {
        occupiedTiles = new Chess[columns, rows];
    }

    private void GenerateCheckerboard()
    {
        GameObject target = checkerboardTarget != null ? checkerboardTarget : gameObject;
        BoxCollider surfaceCollider = target.GetComponent<BoxCollider>();
        if (surfaceCollider == null || surfaceCollider.size.x <= 0f || surfaceCollider.size.z <= 0f)
        {
            Debug.LogError("The checkerboard target needs a BoxCollider with a non-zero X and Z size.", target);
            return;
        }

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            Debug.LogError("Could not find the Universal Render Pipeline/Unlit shader for the checkerboard.", this);
            return;
        }

        checkerboardOverlay = new GameObject("Checkerboard Overlay");
        checkerboardOverlay.transform.SetParent(target.transform, false);
        checkerboardOverlay.layer = target.layer;

        MeshFilter meshFilter = checkerboardOverlay.AddComponent<MeshFilter>();
        MeshRenderer meshRenderer = checkerboardOverlay.AddComponent<MeshRenderer>();
        checkerboardMesh = new Mesh { name = "Checkerboard Mesh" };
        if ((long)columns * rows * 4 > 65535)
            checkerboardMesh.indexFormat = IndexFormat.UInt32;

        int tileCount = columns * rows;
        Vector3[] vertices = new Vector3[tileCount * 4];
        List<int> lightTriangles = new List<int>();
        List<int> darkTriangles = new List<int>();
        Vector3 boundsMin = surfaceCollider.center - surfaceCollider.size * 0.5f;
        float tileWidth = surfaceCollider.size.x / columns;
        float tileDepth = surfaceCollider.size.z / rows;
        float top = surfaceCollider.center.y + surfaceCollider.size.y * 0.5f + checkerboardSurfaceOffset;

        for (int column = 0; column < columns; column++)
        {
            for (int row = 0; row < rows; row++)
            {
                int vertex = (column * rows + row) * 4;
                float xMin = boundsMin.x + column * tileWidth;
                float xMax = xMin + tileWidth;
                float zMin = boundsMin.z + row * tileDepth;
                float zMax = zMin + tileDepth;
                vertices[vertex] = new Vector3(xMin, top, zMin);
                vertices[vertex + 1] = new Vector3(xMin, top, zMax);
                vertices[vertex + 2] = new Vector3(xMax, top, zMax);
                vertices[vertex + 3] = new Vector3(xMax, top, zMin);

                List<int> triangles = (column + row) % 2 == 0 ? lightTriangles : darkTriangles;
                triangles.Add(vertex);
                triangles.Add(vertex + 1);
                triangles.Add(vertex + 2);
                triangles.Add(vertex);
                triangles.Add(vertex + 2);
                triangles.Add(vertex + 3);
            }
        }

        checkerboardMesh.vertices = vertices;
        checkerboardMesh.subMeshCount = 2;
        checkerboardMesh.SetTriangles(lightTriangles, 0);
        checkerboardMesh.SetTriangles(darkTriangles, 1);
        checkerboardMesh.RecalculateNormals();
        checkerboardMesh.RecalculateBounds();
        meshFilter.sharedMesh = checkerboardMesh;

        lightSquareMaterial = new Material(shader)
        {
            name = "Checkerboard Light"
        };
        lightSquareMaterial.color = lightSquareColor;
        darkSquareMaterial = new Material(shader)
        {
            name = "Checkerboard Dark"
        };
        darkSquareMaterial.color = darkSquareColor;
        meshRenderer.sharedMaterials = new[] { lightSquareMaterial, darkSquareMaterial };
        meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;
    }

    private Chess GetPieceAtForGizmo(int column, int row)
    {
        if (occupiedTiles == null || column >= occupiedTiles.GetLength(0) ||
            row >= occupiedTiles.GetLength(1))
        {
            return null;
        }

        return occupiedTiles[column, row];
    }

    private bool IsTouchingTop(Collision collision)
    {
        BoxCollider collider = GetBoardCollider();
        float top = collider.center.y + collider.size.y * 0.5f;
        float tolerance = Mathf.Min(collider.size.x / columns, collider.size.z / rows) * 0.02f;

        for (int i = 0; i < collision.contactCount; i++)
        {
            float contactHeight = transform.InverseTransformPoint(collision.GetContact(i).point).y;
            if (Mathf.Abs(contactHeight - top) <= tolerance)
                return true;
        }

        return false;
    }

    private void UpdatePieceTile(Chess piece)
    {
        if (!TryGetTile(piece.transform.position, out Vector2Int tile))
        {
            RemovePiece(piece);
            return;
        }

        Chess currentOccupant = occupiedTiles[tile.x, tile.y];
        if (currentOccupant != null && currentOccupant != piece)
        {
            RemovePiece(piece);
            return;
        }

        if (piece.OccupiedBoard != this)
            piece.OccupiedBoard?.RemovePiece(piece);
        else if (piece.HasOccupiedTile && piece.OccupiedTile != tile)
            occupiedTiles[piece.OccupiedTile.x, piece.OccupiedTile.y] = null;

        occupiedTiles[tile.x, tile.y] = piece;
        piece.SetOccupiedTile(this, tile);
    }

    internal void RemovePiece(Chess piece)
    {
        if (piece.OccupiedBoard != this)
            return;

        if (piece.HasOccupiedTile && IsInsideBoard(piece.OccupiedTile) &&
            occupiedTiles[piece.OccupiedTile.x, piece.OccupiedTile.y] == piece)
        {
            occupiedTiles[piece.OccupiedTile.x, piece.OccupiedTile.y] = null;
        }

        piece.ClearOccupiedTile(this);
    }

    private bool IsInsideBoard(Vector2Int tile)
    {
        return tile.x >= 0 && tile.x < columns && tile.y >= 0 && tile.y < rows;
    }
}
