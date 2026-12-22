// FlyFile — мини-сервер для приёма файлов с телефона по локальной сети.
//
// Запуск:
//   FlyFileServer.exe         // порт 8765, папка сохранения ~\Documents\FlyFile
//   FlyFileServer.exe -port 9000 -dest D:\drops
//
// Телефон открывает http://<IP-ПК>:8765 в браузере и загружает файлы.
package main

import (
	"embed"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"

	"github.com/skip2/go-qrcode"
)

//go:embed web/index.html
var webFS embed.FS

var destDir string // папка, куда сохраняем принятые файлы
var servePort int  // порт, на котором слушаем (нужен для пересчёта адреса)

var (
	primaryURL string // главный адрес для телефона (показываем в QR)
	urlMu      sync.Mutex
)

func main() {
	port := flag.Int("port", 8765, "порт для прослушивания")
	dest := flag.String("dest", defaultDest(), "папка для сохранения файлов")
	flag.Parse()

	if err := os.MkdirAll(*dest, 0o755); err != nil {
		fmt.Fprintf(os.Stderr, "не удалось создать папку %s: %v\n", *dest, err)
		os.Exit(1)
	}
	destDir = *dest

	mux := http.NewServeMux()
	mux.HandleFunc("/", serveIndex)
	mux.HandleFunc("/upload", handleUpload)
	mux.HandleFunc("/files", handleFiles)
	mux.HandleFunc("/qr", handleQR)
	mux.HandleFunc("/info", handleInfo)

	addr := fmt.Sprintf(":%d", *port)
	srv := &http.Server{
		Addr:         addr,
		Handler:      mux,
		ReadTimeout:  0, // без ограничения: качаем большие видео
		WriteTimeout: 0,
		IdleTimeout:  120 * time.Second,
	}

	servePort = *port
	urls := lanURLs(servePort) // печатаем все адреса при старте
	refreshURL()               // и запоминаем главный (он же будет обновляться)
	fmt.Println("=== FlyFile ===")
	fmt.Println("Папка сохранения:", destDir)
	fmt.Println("Адреса, которые нужно ввести на телефоне:")
	for _, url := range urls {
		fmt.Println("  ", url)
	}
	fmt.Println("(Если Windows спросит про брандмауэр — разреши.)")
	fmt.Println()

	if err := srv.ListenAndServe(); err != nil {
		fmt.Fprintf(os.Stderr, "сервер остановлен: %v\n", err)
		os.Exit(1)
	}
}

func defaultDest() string {
	home, err := os.UserHomeDir()
	if err != nil {
		return "FlyFile"
	}
	return filepath.Join(home, "Documents", "FlyFile")
}

// lanURLs находит локальные IPv4-адреса этой машины и строит URL для телефона.
func lanURLs(port int) []string {
	var urls []string
	ifaces, err := net.Interfaces()
	if err != nil {
		return nil
	}
	for _, iface := range ifaces {
		if iface.Flags&net.FlagUp == 0 || iface.Flags&net.FlagLoopback != 0 {
			continue
		}
		addrs, err := iface.Addrs()
		if err != nil {
			continue
		}
		for _, addr := range addrs {
			var ip net.IP
			switch v := addr.(type) {
			case *net.IPNet:
				ip = v.IP
			case *net.IPAddr:
				ip = v.IP
			}
			if ip == nil || ip.IsLoopback() || ip.To4() == nil {
				continue
			}
			urls = append(urls, fmt.Sprintf("http://%s:%d", ip.String(), port))
		}
	}
	// Короткие частные диапазоны (192.168.x.x и т.п.) показываем первыми.
	sort.SliceStable(urls, func(i, j int) bool {
		return preferred(urls[i]) > preferred(urls[j])
	})
	return urls
}

// refreshURL пересчитывает главный LAN-адрес. Вызывается при каждом /info и /qr,
// так что QR и ссылка не устаревают, если IP поменялся (переподключение Wi-Fi и т.п.).
func refreshURL() string {
	urls := lanURLs(servePort)
	urlMu.Lock()
	defer urlMu.Unlock()
	if len(urls) > 0 {
		primaryURL = urls[0] // обновляем только когда адрес реально найден
	}
	return primaryURL
}

func currentURL() string {
	urlMu.Lock()
	defer urlMu.Unlock()
	return primaryURL
}

func preferred(url string) int {
	switch {
	case strings.Contains(url, "://192.168."):
		return 3
	case strings.Contains(url, "://10."):
		return 2
	case strings.Contains(url, "://172."):
		return 1
	default:
		return 0
	}
}

func serveIndex(w http.ResponseWriter, r *http.Request) {
	if r.URL.Path != "/" {
		http.NotFound(w, r)
		return
	}
	data, err := webFS.ReadFile("web/index.html")
	if err != nil {
		http.Error(w, "страница повреждена", http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	w.Write(data)
}

// handleUpload принимает один файл (поле "file") и сохраняет его в destDir.
// Имя файла очищается от путей и control-символов; при совпадении добавляется " (1)", " (2)" и т.д.
func handleUpload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "нужен POST", http.StatusMethodNotAllowed)
		return
	}
	// Ограничение на размер заголовков формы; сам файл может быть любым.
	if err := r.ParseMultipartForm(32 << 20); err != nil {
		http.Error(w, "не удалось разобрать запрос: "+err.Error(), http.StatusBadRequest)
		return
	}
	defer r.MultipartForm.RemoveAll()

	file, header, err := r.FormFile("file")
	if err != nil {
		http.Error(w, "нет файла (поле \"file\")", http.StatusBadRequest)
		return
	}
	defer file.Close()

	name := safeName(header.Filename)
	target, err := uniquePath(name)
	if err != nil {
		http.Error(w, err.Error(), http.StatusConflict)
		return
	}

	tmp := target + ".part"
	out, err := os.OpenFile(tmp, os.O_WRONLY|os.O_CREATE|os.O_TRUNC, 0o644)
	if err != nil {
		http.Error(w, "не удалось создать файл: "+err.Error(), http.StatusInternalServerError)
		return
	}

	written, err := io.Copy(out, file)
	closeErr := out.Close()
	if err != nil || closeErr != nil {
		os.Remove(tmp)
		http.Error(w, "ошибка записи: "+err.Error(), http.StatusInternalServerError)
		return
	}
	// Атомарное переименование: ".part" -> итоговое имя.
	if err := os.Rename(tmp, target); err != nil {
		os.Remove(tmp)
		http.Error(w, "не удалось завершить запись: "+err.Error(), http.StatusInternalServerError)
		return
	}

	writeJSON(w, map[string]any{
		"ok":   true,
		"name": filepath.Base(target),
		"size": written,
		"path": target,
	})
}

// safeName оставляет из имени только безопасную часть (без путей и мусора).
func safeName(name string) string {
	name = filepath.Base(name) // отрезает всё до последнего "/" или "\"
	name = strings.Map(func(r rune) rune {
		if r < 32 || r == '*' || r == '?' || r == '"' || r == '<' || r == '>' || r == '|' {
			return '_'
		}
		return r
	}, name)
	name = strings.Trim(name, " .")
	if name == "" || name == "." || name == ".." {
		name = "file"
	}
	if len(name) > 120 { // защита от слишком длинных имён
		ext := filepath.Ext(name)
		name = name[:120-len(ext)] + ext
	}
	return name
}

// uniquePath возвращает путь в destDir, который ещё не занят.
func uniquePath(name string) (string, error) {
	path := filepath.Join(destDir, name)
	if _, err := os.Stat(path); os.IsNotExist(err) {
		return path, nil
	}
	ext := filepath.Ext(name)
	stem := strings.TrimSuffix(name, ext)
	for i := 1; i < 1000; i++ {
		candidate := filepath.Join(destDir, fmt.Sprintf("%s (%d)%s", stem, i, ext))
		if _, err := os.Stat(candidate); os.IsNotExist(err) {
			return candidate, nil
		}
	}
	return "", fmt.Errorf("слишком много копий этого файла")
}

// handleFiles отдаёт список уже сохранённых файлов (для подтверждения на странице).
func handleFiles(w http.ResponseWriter, r *http.Request) {
	entries, err := os.ReadDir(destDir)
	if err != nil {
		http.Error(w, "не удалось прочитать папку", http.StatusInternalServerError)
		return
	}
	type fileInfo struct {
		Name string `json:"name"`
		Size int64  `json:"size"`
		Time string `json:"time"`
		mt   time.Time // реальное время для сортировки (в JSON не попадает)
	}
	files := make([]fileInfo, 0, len(entries)) // не null, а [] — иначе страница получает null
	for _, e := range entries {
		if e.IsDir() || strings.HasSuffix(e.Name(), ".part") {
			continue // недописанные временные файлы не показываем
		}
		info, err := e.Info()
		if err != nil {
			continue
		}
		mt := info.ModTime()
		files = append(files, fileInfo{
			Name: e.Name(),
			Size: info.Size(),
			Time: mt.Format("02.01.2006 15:04"),
			mt:   mt,
		})
	}
	// Сначала свежие сверху — по настоящему времени, а не по строке.
	sort.Slice(files, func(i, j int) bool { return files[i].mt.After(files[j].mt) })
	if len(files) > 50 {
		files = files[:50]
	}
	writeJSON(w, files)
}

// handleInfo отдаёт адрес сервера текстом (для окна Windows-приложения).
func handleInfo(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, map[string]any{"url": refreshURL(), "dest": destDir})
}

// handleQR отдаёт QR-код (PNG) с адресом сервера — телефон сканирует камерой.
func handleQR(w http.ResponseWriter, r *http.Request) {
	url := refreshURL()
	if url == "" {
		http.Error(w, "нет доступного адреса", http.StatusNotFound)
		return
	}
	png, err := qrcode.Encode(url, qrcode.Medium, 512)
	if err != nil {
		http.Error(w, "не удалось построить QR", http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", "image/png")
	w.Write(png)
}

func writeJSON(w http.ResponseWriter, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	json.NewEncoder(w).Encode(v)
}
