using System;
using System.ComponentModel;
using Autodesk.Revit.DB;

namespace MaxToolsPrint.Revit
{
    internal sealed class PrintSheetItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public ElementId Id { get; private set; }
        public string UniqueId { get; private set; }
        public string Number { get; private set; }
        public string Name { get; private set; }
        public string SheetSize { get; private set; }
        public string Tom { get; private set; }
        public string DisplayName { get { return Number + " — " + Name; } }

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("IsSelected"));
            }
        }

        public PrintSheetItem(ElementId id, string uniqueId, string number, string name, string tom, string sheetSize)
        {
            SheetSize=sheetSize;
            Id = id;
            UniqueId = uniqueId;
            Number = number ?? string.Empty;
            Name = name ?? string.Empty;
            Tom = string.IsNullOrWhiteSpace(tom) ? "—" : tom;
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
