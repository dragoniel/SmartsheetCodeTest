using CodeTest.Models;
using Smartsheet.Api;
using Smartsheet.Api.Models;

namespace CodeTest.Services
{
    internal class SmartsheetService
    {
        private SmartsheetClient ssClient; // Smartsheet client for API interactions
        private AppSettings settings; // Store settings for later use

        private Dictionary<int, long> columnMap = new Dictionary<int, long>(); // Map from friendly column index to column Id 
        private FileColumns cols; // Store column indexes for later reference
        private IEnumerable<IGrouping<string, Row>> indentGroup;

        public SmartsheetService(AppSettings settings) {
            this.settings = settings;
            ssClient = new SmartsheetBuilder()
               .SetAccessToken(Environment.GetEnvironmentVariable("SMARTSHEET_ACCESS_TOKEN") ?? this.settings.SmartsheetToken)
               .Build();
            cols = this.settings.ColumsIndex;
        }

        /// <summary>
        /// Loads CSV file and processes its contents by importing a sheet and updating related parent and child rows indentations allong with ARR subtotals. 
        /// </summary>
        public void LoadFile()
        {
            DateTime started = DateTime.Now;

            Sheet sheet = ImportFile();
            if (sheet != null && sheet.Id.HasValue)
            {
                var parentRows = AddParentRows(sheet.Id.Value);
                UpdateChildRows(sheet.Id.Value, parentRows);        
            }

            DateTime ended = DateTime.Now;
            Console.WriteLine($"Loading time: {(ended - started).TotalSeconds} seconds");
        }

        /// <summary>
        /// Imports CSV file into Smartsheet as a new sheet. If the specified workspace doesn't exist, it will be created first. The imported sheet will be named with a timestamp prefix for uniqueness.
        /// </summary>
        public Sheet ImportFile()
        {
            //If workspace doesn't exist, create it
            var ws = ssClient.WorkspaceResources.ListWorkspaces().Data.FirstOrDefault(w => w.Name == settings.WorkspaceName);
            if (ws == null)
            {
                ws = ssClient.WorkspaceResources.CreateWorkspace(new Workspace { Name = settings.WorkspaceName });
            }

            if (ws != null && ws.Id.HasValue)
            {
                //Import sheet from CSV
                Sheet sheet = ssClient.WorkspaceResources.SheetResources.ImportCsvSheet(ws.Id.Value, settings.CsvFilePath, $"{DateTime.Now:yyyyMMddHHmmss}_{settings.SheetName}", 0);
                sheet.Workspace = ws; // Store workspace reference for later use
                if (sheet != null && sheet.Id.HasValue)
                {
                    Console.WriteLine($"Sheet imported successfully, sheetName: {sheet.Name}");
                    return sheet;
                }
                else
                {
                    Console.WriteLine("Failed to import sheet.");
                    return null;
                }
            }
            return null;
        }

        /// <summary>
        /// Adds parent rows to the specified sheet based on the grouped data.
        /// </summary>
        /// <param name="sheetId">The ID of the sheet to which parent rows will be added.</param>
        /// <returns>A list of created parent rows.</returns>
        public IList<Row> AddParentRows(long sheetId)
        {
            // Reload the entire sheet
            var sheet = ssClient.SheetResources.GetSheet(sheetId, null, null, null, null, null, null, null);
            Console.WriteLine($"{sheet.Rows.Count} rows loaded.");

            // Build column map of all smartsheet colum Ids
            foreach (Column column in sheet.Columns)
            {
                if (column.Id.HasValue)
                {
                    columnMap[column.Index.Value] = column.Id.Value;
                }
            }

            // Group by State
            indentGroup = sheet.Rows.GroupBy(r => (string)r.Cells[cols.State].Value)
                                    .OrderBy(g => g.Key);

            var parentRows = new List<Row>();

            foreach (var group in indentGroup)
            {
                // Calculate ARR subtotal
                double totalArr = group.Sum(r => (double)r.Cells[cols.ARR].Value);

                // Create parent row
                var parentRow = new Row
                {
                    ToTop = true,
                    Cells = new List<Cell>
                    {
                        new Cell { ColumnId = columnMap[cols.Company], Value = group.Key, Format = ",,1,1,,,,,,,,,,,,," },
                        new Cell { ColumnId = columnMap[cols.ARR], Value = totalArr, Format = ",,1,1,,,,,,,,,,,,," },
                        new Cell { ColumnId = columnMap[cols.State], Value = group.Key, Format = ",,1,1,,,,,,,,,,,,," }
                    }
                };
                parentRows.Add(parentRow);
            }

            // Add parent rows first
            var createdParents = ssClient.SheetResources.RowResources.AddRows(sheetId, parentRows);
            Console.WriteLine($"{parentRows.Count} parent rows added");

            return createdParents;
        }

        /// <summary>
        /// Updates child rows ParentId (indentation) to match the corresponding parent row based on the State column value. This method relies on the parent rows being added first and uses a mapping of State to ParentId to efficiently update child rows in batches.
        /// </summary>
        /// <param name="sheetId">The ID of the sheet containing the child rows to be updated.</param>
        /// <param name="parentRows">A list of parent rows with their IDs and State values.</param>
        public void UpdateChildRows(long sheetId, IList<Row> parentRows)
        { 
            // Map state → parentId
            Dictionary<string, long> parentMap = new Dictionary<string, long>();
            foreach (var parent in parentRows)
            {
                var state = parent.Cells[cols.State].Value.ToString();
                parentMap[state] = parent.Id.Value;
            }

            // update child rows 
            foreach (var group in indentGroup)
            {
                var rowsToUpdate = new List<Row>();

                foreach (var r in group)
                {
                    var updateRow = new Row
                    {
                        Id = r.Id,
                        ParentId = parentMap[group.Key]
                    };
                    rowsToUpdate.Add(updateRow);
                }
                ssClient.SheetResources.RowResources.UpdateRows(sheetId, rowsToUpdate);
                Console.WriteLine($"{rowsToUpdate.Count} child rows grouped with parent {group.Key}");
            }
        }





        /// <summary>
        /// Alternative method creating new Sheet with parent and child rows with correct ParentId from the start, but didn't get and improved performance as expected, because a single batch with all the rows cannot be executed due to Smartsheet API limitations, 
        /// Message from API: Specifying multiple row locations is not yet supported. Each row must use the same row location attribute and value (toBottom, toTop, parentId, siblingId, above)
        /// </summary>
        public void CreateNewSheet(long sheetId, Workspace workspace)
        {
            // Load the entire sheet
            var sheet = ssClient.SheetResources.GetSheet(sheetId, null, null, null, null, null, null, null);
            Console.WriteLine("Loaded " + sheet.Rows.Count + " rows from sheet: " + sheet.Name);

            var newSheet = ssClient.WorkspaceResources.SheetResources.CreateSheet(workspace.Id.Value, new Sheet { Name = $"{DateTime.Now:yyyyMMddHHmmss}_{workspace.Name}_Processed", FromId = sheetId });
            var newSheetId = newSheet.Id.Value;
            newSheet = ssClient.SheetResources.GetSheet(newSheetId, null, null, null, null, null, null, null);
            Console.WriteLine($"Processed file created: {newSheet.Name}");

            // Build column map for later reference
            foreach (Column column in newSheet.Columns)
            {
                if (column.Id.HasValue)
                {
                    columnMap[column.Index.Value] = column.Id.Value;
                }
            }

            // Group by State
            var grouped = sheet.Rows.GroupBy(r => (string)r.Cells[cols.State].Value);

            var parentRows = new List<Row>();

            foreach (var group in grouped)
            {
                // Calculate ARR subtotal
                double totalArr = group.Sum(r => (double)r.Cells[cols.ARR].Value);

                // Create parent row
                var parentRow = new Row
                {
                    ToTop = true,
                    Cells = new List<Cell>
                    {
                        new Cell { ColumnId = columnMap[cols.State], Value = group.Key },
                        new Cell { ColumnId = columnMap[cols.ARR], Value = totalArr }
                    }
                };
                parentRows.Add(parentRow);
            }

            // Add parent rows first
            var createdParents = ssClient.SheetResources.RowResources.AddRows(newSheetId, parentRows);
            Console.WriteLine($"{parentRows.Count} parent rows added");
            // Map state → parentId
            var parentMap = createdParents.ToDictionary(p => p.Cells[cols.State].Value.ToString(), p => p.Id.Value);


            //var childRows = new List<Row>();

            // Add child rows under parents
            foreach (var group in grouped)
            {
                var childRows = new List<Row>();

                foreach (var r in group)
                {
                    var row = new Row
                    {
                        ParentId = parentMap[group.Key],
                        Cells = new List<Cell>
                        {
                            new Cell { ColumnId = columnMap[cols.Company], Value = r.Cells[cols.Company].Value },
                            new Cell { ColumnId = columnMap[cols.Sector], Value = r.Cells[cols.Sector].Value },
                            new Cell { ColumnId = columnMap[cols.ARR], Value = r.Cells[cols.ARR].Value },
                            new Cell { ColumnId = columnMap[cols.Country], Value = r.Cells[cols.Country].Value },
                            new Cell { ColumnId = columnMap[cols.State], Value = r.Cells[cols.State].Value },
                            new Cell { ColumnId = columnMap[cols.City], Value = r.Cells[cols.City].Value },
                            new Cell { ColumnId = columnMap[cols.Postal], Value = r.Cells[cols.Postal].Value },
                            new Cell { ColumnId = columnMap[cols.Address], Value = r.Cells[cols.Address].Value }
                        }
                    };
                    childRows.Add(row);
                }
                ssClient.SheetResources.RowResources.AddRows(newSheetId, childRows);
                Console.WriteLine($"{childRows.Count} child rows added to parent {group.Key}");
            }
            //smartsheet.SheetResources.RowResources.AddRows(newSheetId, childRows);
        }

        /// <summary>
        /// Alternative method without using ParentId, applying Indent to child rows in a separate step. This is less efficient but demonstrates how to manipulate indents directly.
        /// Also had to separated into smaller batches due to same API limitation mentioned in CreateNewSheet method.
        /// </summary>
        public void IndentChildRows(SmartsheetClient smartsheet, long sheetId, Workspace workspace)
        {
            // Load the entire sheet
            var sheet = smartsheet.SheetResources.GetSheet(sheetId, null, null, null, null, null, null, null);
            Console.WriteLine("Loaded " + sheet.Rows.Count + " rows from sheet: " + sheet.Name);

            var newSheet = smartsheet.WorkspaceResources.SheetResources.CreateSheet(workspace.Id.Value, new Sheet { Name = $"{DateTime.Now:yyyyMMddHHmmss}_{workspace.Name}_Processed", FromId = sheetId });
            var newSheetId = newSheet.Id.Value;
            newSheet = smartsheet.SheetResources.GetSheet(newSheetId, null, null, null, null, null, null, null);
            Console.WriteLine($"Processed file created: {newSheet.Name}");

            // Build column map for later reference
            foreach (Column column in newSheet.Columns)
            {
                if (column.Id.HasValue)
                {
                    columnMap[column.Index.Value] = column.Id.Value;
                }
            }

            // Group by State
            var grouped = sheet.Rows.GroupBy(r => (string)r.Cells[cols.State].Value);

            var parentRows = new List<Row>();

            foreach (var group in grouped)
            {
                // Calculate ARR subtotal
                double totalArr = group.Sum(r => (double)r.Cells[cols.ARR].Value);

                // Create parent row
                var parentRow = new Row
                {
                    ToTop = true,
                    Cells = new List<Cell>
                    {
                        new Cell { ColumnId = columnMap[cols.Company], Value = $"*{group.Key}" },
                        new Cell { ColumnId = columnMap[cols.State], Value = group.Key },
                        new Cell { ColumnId = columnMap[cols.ARR], Value = totalArr }
                    }
                };
                parentRows.Add(parentRow);
            }

            // Add parent rows first
            var createdParents = smartsheet.SheetResources.RowResources.AddRows(newSheetId, parentRows);
            Console.WriteLine($"{parentRows.Count} parent rows added");
            // Map state → parentId
            var parentMap = createdParents.ToDictionary(p => p.Cells[cols.State].Value.ToString(), p => p.Id.Value);

            var childRows = new List<Row>();
            // Add child rows under parents
            foreach (var group in grouped)
            {
                foreach (var r in group)
                {
                    var row = new Row
                    {
                        Cells = new List<Cell>
                        {
                            new Cell { ColumnId = columnMap[cols.Company], Value = r.Cells[cols.Company].Value },
                            new Cell { ColumnId = columnMap[cols.Sector], Value = r.Cells[cols.Sector].Value },
                            new Cell { ColumnId = columnMap[cols.ARR], Value = r.Cells[cols.ARR].Value },
                            new Cell { ColumnId = columnMap[cols.Country], Value = r.Cells[cols.Country].Value },
                            new Cell { ColumnId = columnMap[cols.State], Value = r.Cells[cols.State].Value },
                            new Cell { ColumnId = columnMap[cols.City], Value = r.Cells[cols.City].Value },
                            new Cell { ColumnId = columnMap[cols.Postal], Value = r.Cells[cols.Postal].Value },
                            new Cell { ColumnId = columnMap[cols.Address], Value = r.Cells[cols.Address].Value }
                        }
                    };
                    childRows.Add(row);
                }
            }
            smartsheet.SheetResources.RowResources.AddRows(newSheetId, childRows);
            Console.WriteLine($"{childRows.Count} child rows added");

            SortSpecifier sort = new SortSpecifier
            {
                SortCriteria = new List<SortCriterion>
                {
                    new SortCriterion
                    {
                        ColumnId = columnMap[cols.State],
                        Direction = SortDirection.ASCENDING
                    },
                    new SortCriterion
                    {
                        ColumnId = columnMap[cols.Company],
                        Direction = SortDirection.ASCENDING
                    }
                }
            };

            smartsheet.SheetResources.SortSheet(newSheetId, sort);
            Console.WriteLine("Sheet sorted");

            newSheet = smartsheet.SheetResources.GetSheet(newSheetId, null, null, null, null, null, null, null);
            Console.WriteLine("Sorted sheet loaded");


            var rowsToUpdate = new List<Row>();

            foreach (var row in newSheet.Rows)
            {
                if (row.Cells[cols.Company].Value.ToString().StartsWith("*"))
                {
                    if (rowsToUpdate.Count > 0)
                    {
                        smartsheet.SheetResources.RowResources.UpdateRows(newSheetId, rowsToUpdate);
                        Console.WriteLine($"{rowsToUpdate.Count} Indent added");
                        rowsToUpdate.Clear();
                    }
                }

                if (!row.Cells[cols.Company].Value.ToString().StartsWith("*"))
                {
                    var updatedRow = new Row
                    {
                        Id = row.Id,
                        Indent = 1,
                    };

                    rowsToUpdate.Add(updatedRow);
                }
            }

            if (rowsToUpdate.Count > 0)
            {
                smartsheet.SheetResources.RowResources.UpdateRows(newSheetId, rowsToUpdate);
                Console.WriteLine($"{rowsToUpdate.Count} Indent added");
                rowsToUpdate.Clear();
            }

            //smartsheet.SheetResources.RowResources.UpdateRows(newSheetId, rowsToUpdate);
        }
    }
}
