# Нумератор листов

First TrueBIM module.

## Purpose

Renumber Revit sheets with preview, duplicate protection, and configurable numbering rules.
The UI is localized for Russian-speaking users as `Нумератор листов`.

## Planned first workflow

1. Open TrueBIM from the Revit ribbon.
2. Choose Sheet Numbering.
3. Select target sheets.
4. Configure numbering:
   - Prefix
   - Start number
   - Padding
   - Suffix
5. Preview old and new sheet numbers.
6. Apply changes.

## Safety rules

- Never write without preview.
- Detect duplicates before transaction commit.
- Placeholder sheets are visible but excluded from preview/apply unless `Include placeholders` is enabled.
- Keep the operation reversible through one Revit transaction.
- Apply is all-or-nothing; failures roll back the whole transaction.

## Current workflow

1. Open TrueBIM from the Revit ribbon.
2. Open `Нумератор листов`.
3. Select target sheets.
4. Optionally enable `Включать листы-заглушки`.
5. Choose preview order: `Исходный порядок`, `Текущий номер`, `Название`, or `Ручной порядок`.
6. Configure numbering rules.
7. For manual order, select a row and use `Вверх`, `Вниз`, or `Позиция` + `К позиции`.
8. Click `Предпросмотр`.
9. Review `Предпросмотр` and `Статус / проблема`.
10. Optionally click `Экспорт` to save a CSV for review.
11. Click `Применить` only after confirming the changes.

## Manual order model

The table has a `Позиция` column showing the active preview order. Moving a row up, down, or to a numeric position switches the order mode to `Ручной порядок` and invalidates the current preview, so the user must click `Предпросмотр` again before applying. Checkbox selection is stored on each row object and is preserved while rows are reordered.

Changing the order combo to `Исходный порядок`, `Текущий номер`, or `Название` explicitly replaces the manual order with that sorted order and also invalidates the preview.

For grouped or column-sorted rows, use the number in the `Позиция` column. A manual move follows the selected sheet, clears column sorting and keeps that sheet selected. When inserting a sheet into one album, select the new sheet and the affected tail of that album only.

The preview compares final numbers across the selection and reserves all numbers outside it. Use `Скрытый символ` after reviewing conflicts with another album. Apply rechecks the live numbers, writes shifts from the free end and uses one temporary number per cycle for swaps. All assignments share one transaction.

`Apply` is enabled only when:

- at least one eligible sheet is selected;
- preview is current;
- there are no duplicate conflicts;
- at least one preview row changes.

Before writing, the module shows a confirmation dialog with the changed count and the first five `OldNumber -> NewNumber` examples. The write is one Revit transaction, so Revit Undo should revert the operation in one step.

## Regression check on a copy

1. Prepare albums A and B of 100 sheets each, with matching visible numbers 001–100. Use the numbering tool to add invisible suffixes in A. Record sheet IDs, title block IDs and full numbers.
2. Sort by name with grouping enabled. Add a sheet to A, move it before 051 using the position shown on the old 051 row, then move it down and back up. Check that the selected sheet ID stays the same.
3. Preview the new sheet and the remaining tail from 051, with three digits. Resolve conflicts with B using `Скрытый символ`. Apply once and verify 51 changes, ending at 101.
4. Insert another sheet at 051. Verify 52 changes, ending at 102. Check the original 051 by ID at 053. Repeat each preview in the same order and verify zero further changes, including invisible characters.
5. Compare the first 50 sheets in A and all sheets in B against their original full numbers. Check title blocks and undo each operation in one step.

## Exports and logs

Preview export CSV files are written to:

```text
%APPDATA%\TrueBIM\Exports\SheetNumbering\
```

Logs are written to:

```text
%APPDATA%\TrueBIM\Logs\truebim.log
```

## Core workflow status

- Collector: done.
- Rules: done.
- Preview: done.
- Duplicate detection: done.
- Read-only workflow: done.
- Revit write operation: done for sheet number Apply.
- UI skeleton: done.
- Real document read-only preview: done.
- Selection UI: done.
- Preview sorting/order controls: done for original order, current number, and sheet name.
- Manual preview ordering: done for move up, move down, and move to position.
- Russian UI localization, action icons, and tooltips: done.
- Duplicate issues shown in UI: done.
- Apply button: enabled after a changed duplicate-free preview.
- Apply transaction: done with all-or-nothing rollback on failure.
- Apply confirmation: done.
- Preview export: done.
- Placeholder include/exclude control: done.
- Undo behavior: one Revit transaction should roll back Apply in one Undo step.
- Full read-only UI workflow before Apply: done.
- Installer: not finalized.
