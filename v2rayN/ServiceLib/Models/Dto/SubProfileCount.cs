namespace ServiceLib.Models.Dto;

// SaeidN: one row of the per-subscription server count query (group selector).
public class SubProfileCount
{
    public string Subid { get; set; } = string.Empty;

    public int Count { get; set; }
}
