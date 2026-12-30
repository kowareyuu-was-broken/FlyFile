package main

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
	"unicode/utf8"
)

// safeName: путь отрезается, запрещённые символы заменяются, «пустое» имя → file,
// длинное имя режется по символам с сохранением расширения.
func TestSafeName(t *testing.T) {
	tests := []struct {
		in, want string
	}{
		{"file.jpg", "file.jpg"},
		{`C:\Users\me\file.jpg`, "file.jpg"},
		{"../../etc/passwd", "passwd"},
		{`a*b?c"d<e>f.txt`, "a_b_c_d_e_f.txt"},
		{"  file.jpg  ", "file.jpg"},
		{"...", "file"},
		{"", "file"},
		{".", "file"},
		{"..", "file"},
		{"\x00\x01bad\x1f", "__bad_"},
		{"отчёт.txt", "отчёт.txt"},
	}
	for _, tc := range tests {
		if got := safeName(tc.in); got != tc.want {
			t.Errorf("safeName(%q) = %q, want %q", tc.in, got, tc.want)
		}
	}

	// Длинное имя: 200 символов + расширение, итог — ровно 120 символов, ext цел.
	long := strings.Repeat("ф", 200) + ".txt"
	got := safeName(long)
	if utf8.RuneCountInString(got) != 120 {
		t.Errorf("safeName(long) length = %d runes, want 120", utf8.RuneCountInString(got))
	}
	if filepath.Ext(got) != ".txt" {
		t.Errorf("safeName(long) ext = %q, want .txt", filepath.Ext(got))
	}
}

// uniquePath: имя свободно → путь как есть; занято → « (1)», « (2)»; без расширения — то же.
func TestUniquePath(t *testing.T) {
	dir := t.TempDir()
	old := destDir
	destDir = dir
	defer func() { destDir = old }()

	// Первый файл: путь равен имени.
	got, err := uniquePath("img.png")
	if err != nil {
		t.Fatalf("uniquePath: %v", err)
	}
	if got != filepath.Join(dir, "img.png") {
		t.Errorf("uniquePath(img.png) = %q", got)
	}

	// Создаём img.png и img (1).png — следующий должен быть (2).
	os.WriteFile(filepath.Join(dir, "img.png"), []byte("x"), 0o644)
	os.WriteFile(filepath.Join(dir, "img (1).png"), []byte("x"), 0o644)
	got, err = uniquePath("img.png")
	if err != nil {
		t.Fatalf("uniquePath: %v", err)
	}
	if got != filepath.Join(dir, "img (2).png") {
		t.Errorf("uniquePath(img.png) = %q, want img (2).png", got)
	}

	// Имя без расширения: занято → « (1)» без точки.
	os.WriteFile(filepath.Join(dir, "report"), []byte("x"), 0o644)
	got, err = uniquePath("report")
	if err != nil {
		t.Fatalf("uniquePath: %v", err)
	}
	if got != filepath.Join(dir, "report (1)") {
		t.Errorf("uniquePath(report) = %q, want report (1)", got)
	}
}

// contentDisposition: кириллица уходит в filename*=UTF-8 (escape-ом), не в чистом виде.
func TestContentDisposition(t *testing.T) {
	cd := contentDisposition("отчёт.txt")
	if !strings.Contains(cd, `filename="`) || !strings.Contains(cd, "filename*=UTF-8''") {
		t.Errorf("contentDisposition malformed: %q", cd)
	}
	if strings.Contains(cd, "отчёт") {
		t.Errorf("raw Cyrillic leaked into header: %q", cd)
	}
}

// handleFileList: пагинация (limit/offset), сортировка по времени, cap лимита.
func TestHandleFileList(t *testing.T) {
	dir := t.TempDir()
	old := destDir
	destDir = dir
	defer func() { destDir = old }()

	names := []string{"a.txt", "b.txt", "c.txt"}
	for i, n := range names {
		f := filepath.Join(dir, n)
		if err := os.WriteFile(f, []byte(n), 0o644); err != nil {
			t.Fatal(err)
		}
		// Разное время, чтобы порядок был детерминированным.
		os.Chtimes(f, nowMinus(i), nowMinus(i))
	}
	// .part не показываем
	os.WriteFile(filepath.Join(dir, "x.part"), []byte("x"), 0o644)

	// Все три файла, сортировка по времени (c, b, a).
	rec := httptest.NewRecorder()
	handleFileList(rec, httptest.NewRequest(http.MethodGet, "/files", nil))
	var files []struct {
		Name string `json:"name"`
		Size int64  `json:"size"`
	}
	if err := json.Unmarshal(rec.Body.Bytes(), &files); err != nil {
		t.Fatalf("json: %v", err)
	}
	if len(files) != 3 {
		t.Fatalf("got %d files, want 3", len(files))
	}
	if files[0].Name != "c.txt" {
		t.Errorf("first file = %q, want c.txt (newest first)", files[0].Name)
	}

	// limit=2 → 2 записи; offset=2 → одна запись.
	rec = httptest.NewRecorder()
	handleFileList(rec, httptest.NewRequest(http.MethodGet, "/files?limit=2&offset=2", nil))
	files = files[:0]
	if err := json.Unmarshal(rec.Body.Bytes(), &files); err != nil {
		t.Fatalf("json: %v", err)
	}
	if len(files) != 1 || files[0].Name != "a.txt" {
		t.Errorf("limit=2&offset=2 → %d files (first=%q), want 1 file a.txt", len(files), files[0].Name)
	}

	// offset за пределами — пустой список, не ошибка.
	rec = httptest.NewRecorder()
	handleFileList(rec, httptest.NewRequest(http.MethodGet, "/files?offset=100", nil))
	files = files[:0]
	if err := json.Unmarshal(rec.Body.Bytes(), &files); err != nil {
		t.Fatalf("json: %v", err)
	}
	if len(files) != 0 {
		t.Errorf("offset=100 → %d files, want 0", len(files))
	}
}

// handleFileDelete: удаляет существующий файл; обход пути отсечён (Base + префикс).
func TestHandleFileDelete(t *testing.T) {
	dir := t.TempDir()
	old := destDir
	destDir = dir
	defer func() { destDir = old }()

	f := filepath.Join(dir, "keep.txt")
	os.WriteFile(f, []byte("x"), 0o644)

	rec := httptest.NewRecorder()
	handleFileDelete(rec, httptest.NewRequest(http.MethodDelete, "/files?name=keep.txt", nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("delete existing: code %d", rec.Code)
	}
	if _, err := os.Stat(f); !os.IsNotExist(err) {
		t.Error("file still exists after delete")
	}

	// ../../Windows/system.ini → Base = system.ini → не найден (404), а не удаление чужого.
	rec = httptest.NewRecorder()
	handleFileDelete(rec, httptest.NewRequest(http.MethodDelete, "/files?name=../../Windows/system.ini", nil))
	if rec.Code != http.StatusNotFound {
		t.Errorf("traversal delete: code %d, want 404", rec.Code)
	}

	// Нет имени — 400.
	rec = httptest.NewRecorder()
	handleFileDelete(rec, httptest.NewRequest(http.MethodDelete, "/files", nil))
	if rec.Code != http.StatusBadRequest {
		t.Errorf("no name: code %d, want 400", rec.Code)
	}
}

func nowMinus(i int) time.Time { return time.Now().Add(time.Duration(i) * time.Second) }
