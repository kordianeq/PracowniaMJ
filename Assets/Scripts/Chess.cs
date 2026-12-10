using UnityEngine;

public enum ChessPieceType
{
    Pawn,
    Rook,
    Knight,
    Bishop,
    Queen,
    King
}

public enum ChessSide
{
    White,
    Black
}

[RequireComponent(typeof(Rigidbody))]
public class Chess : MonoBehaviour
{
    [SerializeField] private ChessPieceType pieceType;
    [SerializeField] private ChessSide side;

    public ChessPieceType PieceType => pieceType;
    public ChessSide Side => side;
    public BoardMain OccupiedBoard { get; private set; }
    public Vector2Int OccupiedTile { get; private set; }
    public bool HasOccupiedTile { get; private set; }
    public bool IsGrabbed { get; private set; }

    private void Awake()
    {
        if (GetComponentInChildren<Collider>() == null)
            gameObject.AddComponent<BoxCollider>();
    }

    internal void SetOccupiedTile(BoardMain board, Vector2Int tile)
    {
        OccupiedBoard = board;
        OccupiedTile = tile;
        HasOccupiedTile = true;
    }

    internal void ClearOccupiedTile(BoardMain board)
    {
        if (OccupiedBoard != board)
            return;

        OccupiedBoard = null;
        HasOccupiedTile = false;
    }

    internal void SetGrabbed(bool grabbed)
    {
        IsGrabbed = grabbed;
    }
}
