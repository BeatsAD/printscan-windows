package bridge

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestLostClaimResponseCanBeReconciledWithoutNewJob(t *testing.T) {
	f := setup(t)
	c := f.phone("phone")
	f.ready()
	id := f.create(c, strings.Repeat("claim-retry", 3))
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 200)
	// Commit the claim and discard its response, as with a desktop timeout.
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
	f.now = f.now.Add(3 * time.Second)
	next := object(t, f.call("GET", "/control/next", nil, true, nil, nil))
	if next["kind"] != "start" || next["job"].(map[string]any)["id"] != id {
		t.Fatal(next)
	}
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", map[string]any{"status": "preparing", "sequence": 2, "message": "preparing", "pages": 0}, true, nil, nil), 200)
	f.now = f.now.Add(2 * time.Minute)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
	if len(f.s.jobs) != 1 {
		t.Fatal("claim recovery created another job")
	}
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 409)
}

func TestCancellationWinsOverUnconfirmedClaimAndReleasesPhone(t *testing.T) {
	f := setup(t)
	c := f.phone("phone")
	f.ready()
	id := f.create(c, strings.Repeat("cancel-race", 3))
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	expect(t, f.call("POST", "/api/jobs/"+id+"/cancel", nil, false, c, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 409)
	next := object(t, f.call("GET", "/control/next", nil, true, nil, nil))
	if next["kind"] != "cancel" {
		t.Fatal(next)
	}
	// The desktop durably stores a cancelled record before acknowledging delivery.
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", map[string]any{"status": "cancelled", "sequence": 1, "message": "cancelled", "pages": 0}, true, nil, nil), 200)
	expect(t, f.call("POST", "/control/jobs/"+id+"/cancel-ack", nil, true, nil, nil), 200)
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
	result := object(t, f.call("GET", "/api/jobs/"+id, nil, false, c, nil))
	if result["status"] != "cancelled" {
		t.Fatal(result)
	}
	f.create(c, strings.Repeat("next-safe", 3))
}

func TestLargeJpegResultsCompleteAndRemainDownloadable(t *testing.T) {
	f := setup(t)
	c := f.phone("phone")
	f.ready()
	id := f.create(c, strings.Repeat("many-jpeg", 3))
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	root := testDirectory(t)
	files := make([]Artifact, 500)
	for i := range files {
		name := fmt.Sprintf("扫描_20261117_090000_abcdef_%03d.jpg", i+1)
		files[i] = Artifact{Name: name, Path: filepath.Join(root, name)}
	}
	image := []byte{0xff, 0xd8, 0xff, 0xd9}
	if err := os.WriteFile(files[0].Path, image, 0600); err != nil {
		t.Fatal(err)
	}
	event := map[string]any{"status": "succeeded", "sequence": 503, "pages": 500, "message": "扫描完成", "files": files}
	body, err := json.Marshal(event)
	if err != nil || len(body) <= 32768 {
		t.Fatal("fixture must exceed old limit", err)
	}
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", event, true, nil, nil), 200)
	result := object(t, f.call("GET", "/api/jobs/"+id, nil, false, c, nil))
	if result["status"] != "succeeded" || len(result["files"].([]any)) != 500 {
		t.Fatal("large results not preserved")
	}
	download := f.call("GET", "/api/jobs/"+id+"/files/0", nil, false, c, nil)
	expect(t, download, 200)
	if download.Body.String() != string(image) {
		t.Fatal("download mismatch")
	}
	if strings.Contains(f.call("GET", "/api/jobs/"+id, nil, false, c, nil).Body.String(), root) {
		t.Fatal("local path leaked")
	}
	f.create(c, strings.Repeat("after-jpeg", 3))
}

func TestLargerControlEventsDoNotEnlargePhoneRequestLimit(t *testing.T) {
	f := setup(t)
	c := f.phone("phone")
	f.ready()
	p := params()
	p.Source = strings.Repeat("x", 40000)
	expect(t, f.call("POST", "/api/jobs", p, false, c, map[string]string{"Idempotency-Key": strings.Repeat("oversized", 3)}), 400)
	id := f.create(c, strings.Repeat("event-limit", 3))
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	event := map[string]any{"status": "failed", "sequence": 1, "message": strings.Repeat("x", 16<<20), "pages": 0}
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", event, true, nil, nil), 400)
	if f.s.jobs[id].Status != "accepted" {
		t.Fatal("oversize event partially changed job")
	}
}

func TestUnconfirmedClaimDeadlineNeverStartsOldScanAndCanReconcileResult(t *testing.T) {
	f := setup(t)
	c := f.phone("phone")
	f.ready()
	id := f.create(c, strings.Repeat("claim-expiry", 3))
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 200)
	f.now = f.now.Add(21 * time.Second)
	f.ready()
	expect(t, f.call("GET", "/control/next", nil, true, nil, nil), 204)
	expect(t, f.call("POST", "/control/jobs/"+id+"/claim", nil, true, nil, nil), 409)
	job := object(t, f.call("GET", "/api/jobs/"+id, nil, false, c, nil))
	if job["status"] != "interrupted" {
		t.Fatal(job)
	}
	f.create(c, strings.Repeat("after-expiry", 3))
	// If execution had already begun locally, its final saved result remains recoverable.
	file := filepath.Join(testDirectory(t), "late-result.pdf")
	event := map[string]any{"status": "succeeded", "sequence": 5, "pages": 1, "message": "saved locally", "files": []Artifact{{Name: "late-result.pdf", Path: file}}}
	expect(t, f.call("POST", "/control/jobs/"+id+"/events", event, true, nil, nil), 200)
	result := object(t, f.call("GET", "/api/jobs/"+id, nil, false, c, nil))
	if result["status"] != "succeeded" {
		t.Fatal("late durable result was lost", result)
	}
}
