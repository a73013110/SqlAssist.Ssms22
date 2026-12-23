namespace SqlAssist.Metadata.Model;

/// <summary>索引的結構；決定 <c>CREATE INDEX</c> 的寫法，以及寫不寫得出來。</summary>
public enum SqlIndexForm
{
    /// <summary>叢集或非叢集的資料列索引，有索引鍵與排序方向。</summary>
    Rowstore,

    /// <summary>叢集資料行存放區：涵蓋整張資料表，不收資料行清單。</summary>
    ClusteredColumnstore,

    /// <summary>非叢集資料行存放區：收資料行清單，但沒有排序方向也沒有 <c>INCLUDE</c>。</summary>
    NonclusteredColumnstore,

    /// <summary>XML、空間、雜湊等：定義的一部分不在這一層讀的目錄檢視上。</summary>
    Other
}
