// FlyFile — мини-сервер для приёма файлов с телефона по локальной сети (Wi-Fi).
//
// Запуск:
//   FlyFileServer.exe                    // порт 8765, папка ~\Documents\FlyFile
//   FlyFileServer.exe -port 9000 -dest D:\drops
//   FlyFileServer.exe -pin 4821          //require код подключения (4 цифры)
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
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"github.com/skip2/go-qrcode"
)

//go:embed web/index.html
var webFS embed.FS

var destDir string // папка, куда сохраняем принятые файлы
var servePort int  // порт, на котором слушаем (нужен для пересчёта адреса)
var appPin string  // код подключения; пусто = без кода

var (
	primaryURL string
	urlMu      sync.Mutex
	// uploadMu сериализует «выбор имени + переименование», чтобы два одинаковых
	// имени не заняли одну и ту же цель (сама копия идёт в свой уникальный .part).
	uploadMu sync.Mutex
)

func main() {
	port := flag.Int("port", 8765, "порт для прослушивания")
	dest := flag.String("dest", defaultDest(), "папка для сохранения файлов")
	pin := flag.String("pin", "", "код подключения (пусто = без кода)")
	flag.Parse()

	if err := os.MkdirAll(*dest, 0o755); err != nil {
		fmt.Fprintf(os.Stderr, "не удалось создать папку %s: %v\n", *dest, err)
		os.Exit(1)
	}
	destDir = *dest
	appPin = strings.TrimSpace(*pin)

	cleanupParts(destDir) // убрать недописанные .part от прошлых запусков

	mux := http.NewServeMux()
	mux.HandleFunc("/", serveIndex)
	mux.HandleFunc("/info", handleInfo) // публичный: говорит странице, нужен ли код
	mux.HandleFunc("/qr", handleQR)     // публичный: QR с адресом (и кодом, если задан)
	mux.HandleFunc("/upload", requirePin(handleUpload))
	mux.HandleFunc("/files", requirePin(handleFiles))
	mux.HandleFunc("/download", requirePin(handleDownload))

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
	if appPin != "" {
		fmt.Println("Код подключения:", appPin, "(вводится на телефоне при первом заходе)")
	}
	fmt.Println("Адреса, которые нужно ввести на телефоне:")
	for _, u := range urls {
		fmt.Println("  ", u)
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

// requirePin оборачивает обработчик: если задан код, запрос обязан нести его
// (заголовок X-Pin или параметр ?pin=), иначе 401.
func requirePin(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if appPin == "" {
			next(w, r)
			return
		}
		got := r.Header.Get("X-Pin")
		if got == "" {
			got = r.URL.Query().Get("pin")
		}
		if got != appPin {
			http.Error(w, "нужен код подключения", http.StatusUnauthorized)
			return
		}
		next(w, r)
	}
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

func preferred(u string) int {
	switch {
	case strings.Contains(u, "://192.168."):
		return 3
	case strings.Contains(u, "://10."):
		return 2
	case strings.Contains(u, "://172."):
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
	w.Header().Set("Cache-Control", "no-store") // всегда актуальная страница
	w.Write(data)
}

// handleUpload принимает один файл (поле «file») и атомарно сохраняет его.
func handleUpload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "нужен POST", http.StatusMethodNotAllowed)
		return
	}
	if err := r.ParseMultipartForm(32 << 20); err != nil { // 32 МБ в памяти, остальное на диск
		http.Error(w, "не удалось разобрать запрос: "+err.Error(), http.StatusBadRequest)
		return
	}
	defer r.MultipartForm.RemoveAll()

	file, header, err := r.FormFile("file")
	if err != nil {
		http.Error(w, "не найден файл (поле «file»)", http.StatusBadRequest)
		return
	}
	defer file.Close()

	name := safeName(header.Filename)

	// Каждый файл пишет в свой УНИКАЛЬНЫЙ .part — одинаковые имена больше не
	// смешивают содержимое (раньше оба шли в один и тот же target.part).
	tmp, err := os.CreateTemp(destDir, ".flyfile-*.part")
	if err != nil {
		http.Error(w, "не удалось создать временный файл: "+err.Error(), http.StatusInternalServerError)
		return
	}
	tmpName := tmp.Name()

	written, err := io.Copy(tmp, file)
	closeErr := tmp.Close()
	if err != nil || closeErr != nil {
		os.Remove(tmpName)
		http.Error(w, "не удалось сохранить файл: "+err.Error(), http.StatusInternalServerError)
		return
	}

	// Свободное имя и переименование — под замком, чтобы два параллельных
	// одноимённых файла не встали в одну цель.
	uploadMu.Lock()
	target, err := uniquePath(name)
	if err == nil {
		err = os.Rename(tmpName, target)
	}
	uploadMu.Unlock()
	if err != nil {
		os.Remove(tmpName)
		http.Error(w, err.Error(), http.StatusInternalServerError)
		return
	}

	writeJSON(w, map[string]any{
		"ok":   true,
		"name": filepath.Base(target),
		"size": written,
		"path": target,
	})
}

// handleFiles отдаёт список уже сохранённых файлов (для подтверждения на странице
// и для раздела «скачать на телефон»).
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

// handleDownload отдаёт один сохранённый файл на телефон (раздача ПК → телефон).
func handleDownload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "нужен GET", http.StatusMethodNotAllowed)
		return
	}
	name := r.URL.Query().Get("name")
	if name == "" {
		http.Error(w, "не указано имя файла", http.StatusBadRequest)
		return
	}
	// Защита от обхода пути: оставляем только имя файла, потом проверяем,
	// что итоговый путь реально лежит внутри папки сохранения.
	clean := filepath.Base(name)
	full := filepath.Join(destDir, clean)
	absDir, _ := filepath.Abs(destDir)
	absFull, _ := filepath.Abs(full)
	if !strings.HasPrefix(absFull, absDir+string(os.PathSeparator)) {
		http.Error(w, "файл не найден", http.StatusNotFound)
		return
	}
	info, err := os.Stat(full)
	if err != nil || info.IsDir() {
		http.Error(w, "файл не найден", http.StatusNotFound)
		return
	}
	f, err := os.Open(full)
	if err != nil {
		http.Error(w, "не удалось открыть файл", http.StatusInternalServerError)
		return
	}
	defer f.Close()
	w.Header().Set("Content-Disposition", contentDisposition(clean))
	http.ServeContent(w, r, clean, info.ModTime(), f)
}

// contentDisposition строкает заголовок «скачать» так, чтобы работали и русские имена.
func contentDisposition(name string) string {
	ascii := strings.Map(func(r rune) rune {
		if r < 32 || r > 126 || r == '"' || r == '\\' {
			return '_'
		}
		return r
	}, name)
	if ascii == "" {
		ascii = "file"
	}
	return fmt.Sprintf(`attachment; filename="%s"; filename*=UTF-8''%s`, ascii, url.PathEscape(name))
}

// cleanupParts удаляет недописанные временные файлы, оставшиеся от прошлых запусков.
func cleanupParts(dir string) {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return
	}
	for _, e := range entries {
		if e.IsDir() {
			continue
		}
		if strings.HasSuffix(e.Name(), ".part") {
			os.Remove(filepath.Join(dir, e.Name()))
		}
	}
}

// safeName превращает произвольное имя в безопасное для файловой системы.
func safeName(name string) string {
	name = filepath.Base(name) // отрезаем путь, если прислали «C:\...\file.jpg»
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
	// Обрезаем по СИМВОЛАМ (а не байтам), оставляя место под расширение —
	// иначе длинное русское имя резалось бы посреди буквы.
	const maxLen = 120
	if utf8.RuneCountInString(name) > maxLen {
		ext := filepath.Ext(name)
		stem := strings.TrimSuffix(name, ext)
		budget := maxLen - utf8.RuneCountInString(ext)
		if budget < 1 {
			budget = 1
		}
		runes := []rune(stem)
		if len(runes) > budget {
			stem = string(runes[:budget])
		}
		name = stem + ext
	}
	return name
}

// uniquePath возвращает путь, которого ещё нет: «файл.jpg», «файл (1).jpg», ...
func uniquePath(name string) (string, error) {
	target := filepath.Join(destDir, name)
	for i := 0; i < 1000; i++ {
		if _, err := os.Stat(target); os.IsNotExist(err) {
			return target, nil
		} else if err != nil {
			return "", err
		}
		ext := filepath.Ext(name)
		stem := strings.TrimSuffix(name, ext)
		target = filepath.Join(destDir, fmt.Sprintf("%s (%d)%s", stem, i+1, ext))
	}
	return "", fmt.Errorf("слишком много дубликатов имени")
}

// handleInfo отдаёт адрес сервера текстом (для окна Windows-приложения).
func handleInfo(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, map[string]any{
		"url":         refreshURL(),
		"dest":        destDir,
		"pinRequired": appPin != "",
	})
}

// handleQR отдаёт QR-код (PNG) с адресом сервера — телефон сканирует камерой.
// Если задан PIN, он вкладывается в URL (?pin=...), чтобы телефон подхватил код сам.
func handleQR(w http.ResponseWriter, r *http.Request) {
	u := refreshURL()
	if u == "" {
		http.Error(w, "нет доступного адреса", http.StatusNotFound)
		return
	}
	target := u
	if appPin != "" {
		target = u + "?pin=" + url.PathEscape(appPin)
	}
	png, err := qrcode.Encode(target, qrcode.Medium, 512)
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