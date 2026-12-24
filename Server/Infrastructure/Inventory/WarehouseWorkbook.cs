using System.IO.Compression;
using ClosedXML.Excel;

namespace Infrastructure.Inventory;

/// <summary>The Excel files of the warehouse list. Cells are always written as text, so no value becomes a formula.</summary>
public static class WarehouseWorkbook
{
	public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
	public const int MaxFileBytes = 512 * 1024;
	public const int MaxRows = 500;
	private const long MaxUnpackedBytes = 20 * 1024 * 1024;

	public static byte[] Write(string sheetName, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
	{
		using var workbook = new XLWorkbook();
		var sheet = workbook.Worksheets.Add(sheetName);
		sheet.RightToLeft = true;
		for (var column = 0; column < headers.Count; column++)
		{
			sheet.Cell(1, column + 1).SetValue(headers[column]).Style.Font.Bold = true;
		}

		var line = 2;
		foreach (var row in rows)
		{
			for (var column = 0; column < row.Count; column++)
			{
				var cell = sheet.Cell(line, column + 1);
				cell.Style.NumberFormat.Format = "@";
				// A leading apostrophe is read as Excel's quote prefix and dropped, so one is added for it to take.
				cell.SetValue(row[column].StartsWith('\'') ? "'" + row[column] : row[column]);
			}

			line++;
		}

		sheet.SheetView.FreezeRows(1);
		for (var column = 1; column <= headers.Count; column++)
		{
			sheet.Column(column).Width = 22;
			// Typed cells stay text too, so a code or phone number in the template keeps its leading zero.
			sheet.Column(column).Style.NumberFormat.Format = "@";
		}

		using var stream = new MemoryStream();
		workbook.SaveAs(stream);
		return stream.ToArray();
	}

	/// <summary>
	/// Reads a file built on a template: <paramref name="wrongHeader"/> is set, and nothing returned, when the header row
	/// is not the one of the template, so a sheet of another kind is never read column by column into the wrong fields.
	/// </summary>
	public static List<(int Row, string[] Cells)>? ReadTemplate(
		byte[] content, IReadOnlyList<string> headers, out bool wrongHeader, Action<Exception>? unreadable = null) =>
		Read(content, headers.Count, headers, out wrongHeader, unreadable);

	/// <summary>
	/// The non-empty data rows under the header row of the first sheet, each with its sheet row number and exactly
	/// <paramref name="columns"/> texts; null when the file is not a readable workbook within the limits or holds a formula.
	/// </summary>
	public static List<(int Row, string[] Cells)>? Read(byte[] content, int columns, Action<Exception>? unreadable = null) =>
		Read(content, columns, headers: null, out _, unreadable);

	private static List<(int Row, string[] Cells)>? Read(
		byte[] content, int columns, IReadOnlyList<string>? headers, out bool wrongHeader, Action<Exception>? unreadable)
	{
		wrongHeader = false;
		if (content.Length is 0 or > MaxFileBytes)
		{
			return null;
		}

		try
		{
			using var stream = new MemoryStream(content, writable: false);
			// An xlsx file is a zip; refuse one that unpacks to far more than its rows could need.
			using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
			{
				if (zip.Entries.Sum(x => x.Length) > MaxUnpackedBytes)
				{
					return null;
				}
			}

			stream.Position = 0;
			using var workbook = new XLWorkbook(stream);
			var rows = new List<(int, string[])>();
			if (headers is not null)
			{
				var first = workbook.Worksheet(1).Row(1);
				wrongHeader = Enumerable.Range(1, columns).Any(x =>
					first.Cell(x).HasFormula || HeaderKey(first.Cell(x).GetString()) != HeaderKey(headers[x - 1]));
				if (wrongHeader)
				{
					return null;
				}
			}

			foreach (var row in workbook.Worksheet(1).RowsUsed().Where(x => x.RowNumber() > 1))
			{
				// Reading a formula cell's text can run the formula (EXC-6), and the template never needs one.
				if (Enumerable.Range(1, columns).Any(x => row.Cell(x).HasFormula))
				{
					return null;
				}

				var cells = Enumerable.Range(1, columns).Select(x => row.Cell(x).GetString().Trim()).ToArray();
				if (cells.All(x => x.Length == 0))
				{
					continue;
				}

				rows.Add((row.RowNumber(), cells));
				if (rows.Count > MaxRows)
				{
					return null;
				}
			}

			return rows;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException)
		{
			unreadable?.Invoke(exception);
			return null;
		}
	}

	/// <summary>A header retyped on another keyboard still matches.</summary>
	private static string HeaderKey(string value) => value.Trim().Replace('ي', 'ی').Replace('ك', 'ک');
}
