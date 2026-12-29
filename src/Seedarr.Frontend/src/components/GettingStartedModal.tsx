import React, {
  useState,
  useEffect,
  useCallback,
  useMemo,
  useRef,
} from "react";
import { useNavigate } from "react-router";
import { useTranslation } from "../i18n";
import { useModalRegistration } from "./ModalProvider";
import { useFocusTrap } from "../hooks/useFocusTrap";
import {
  useCreateDownloadClient,
  useTestDirectDownloadClient,
  useCreateIndexer,
  useTestDirectIndexer,
  useArrConnections,
  useCreateArrConnection,
  useUpdateArrConnection,
  useTestDirectArrConnection,
  useCategories,
  useCreateCategory,
  useUpdateCategory,
  useDiskSpace,
  useGeneralConfig,
  useSaveGeneralConfig,
} from "../api/hooks";
import type {
  DownloadClientDefinition,
  DownloadClientTestResult,
  IndexerDefinition,
  IndexerTestResult,
  ArrConnection,
  ArrTestResult,
} from "../api/types";
import {
  TextInput,
  SelectInput,
  Toggle,
  NumberInput,
} from "../pages/settings/shared";
import { LanguageSelector } from "./LanguageSelector";
import { apiClient } from "../api/client";

import { formatBytes } from "../utils/formatters";
import { ownValue } from "../utils/ownValue";

export const STORAGE_KEY_HIDE_GUIDE = "seedarr_hide_getting_started";

export interface ValidationResult {
  valid: boolean;
  error?: string;
}

export function isValidHttpUrl(stringUrl?: string): boolean {
  if (!stringUrl || !stringUrl.trim()) return false;
  try {
    const parsed = new URL(stringUrl.trim());
    return parsed.protocol === "http:" || parsed.protocol === "https:";
  } catch {
    return false;
  }
}

export function isValidAbsolutePath(path?: string): boolean {
  if (!path || !path.trim()) return false;
  const trimmed = path.trim();
  if (trimmed.includes("\0") || trimmed.includes("..")) return false;
  return (
    trimmed.startsWith("/") ||
    /^[A-Za-z]:[/\\]/.test(trimmed) ||
    trimmed.startsWith("\\\\")
  );
}

export function validateClientConfig(
  client: Partial<DownloadClientDefinition>,
): ValidationResult {
  if (!client.host || !client.host.trim()) {
    return {
      valid: false,
      error: "Host is required (e.g. localhost or 192.168.1.100).",
    };
  }
  const port = Number(client.port);
  if (Number.isNaN(port) || port < 1 || port > 65535 || !Number.isInteger(port)) {
    return {
      valid: false,
      error: "Port must be an integer between 1 and 65535.",
    };
  }
  return { valid: true };
}

export function validateIndexerConfig(
  indexer: Partial<IndexerDefinition>,
  isLive = true,
): ValidationResult {
  if (!indexer.name || !indexer.name.trim()) {
    return { valid: false, error: "Indexer name is required." };
  }
  if (!indexer.url || !indexer.url.trim()) {
    return { valid: false, error: "URL is required." };
  }
  if (!isValidHttpUrl(indexer.url)) {
    return {
      valid: false,
      error:
        "URL must be a valid HTTP or HTTPS address (e.g. http://prowlarr:9696).",
    };
  }
  if (isLive && (!indexer.apiKey || !indexer.apiKey.trim())) {
    return {
      valid: false,
      error: "API Key is required to connect to Prowlarr.",
    };
  }
  return { valid: true };
}

export function validateArrConfig(
  arr: Partial<ArrConnection>,
  isLive = true,
): ValidationResult {
  if (!arr.name || !arr.name.trim()) {
    return { valid: false, error: "Connection name is required." };
  }
  if (!arr.url || !arr.url.trim()) {
    return { valid: false, error: "URL is required." };
  }
  if (!isValidHttpUrl(arr.url)) {
    return {
      valid: false,
      error: `URL must be a valid HTTP or HTTPS address (e.g. http://localhost:${arr.arrType === "Radarr" ? "7878" : arr.arrType === "Lidarr" ? "8686" : "8989"}).`,
    };
  }
  if (isLive && (!arr.apiKey || !arr.apiKey.trim())) {
    return {
      valid: false,
      error: `API Key is required to connect to ${arr.arrType || "service"}.`,
    };
  }
  return { valid: true };
}

export function validateStorageConfig(storage: {
  defaultDownloadPath?: string;
  completedPath?: string;
}): ValidationResult {
  if (!storage.defaultDownloadPath || !storage.defaultDownloadPath.trim()) {
    return { valid: false, error: "Default download directory is required." };
  }
  if (!isValidAbsolutePath(storage.defaultDownloadPath)) {
    return {
      valid: false,
      error:
        "Default download directory must be an absolute path (e.g. /downloads or C:\Downloads) and cannot contain '..' sequences.",
    };
  }
  if (storage.completedPath && storage.completedPath.trim()) {
    if (!isValidAbsolutePath(storage.completedPath)) {
      return {
        valid: false,
        error:
          "Completed directory must be an absolute path (e.g. /downloads/completed or C:\Downloads\Completed) and cannot contain '..' sequences.",
      };
    }
  }
  return { valid: true };
}

interface GettingStartedModalProps {
  isOpen: boolean;
  onClose: () => void;
}

type GuideMode = "readonly" | "interactive";

interface StepMeta {
  id: string;
  stepNum: number;
  icon: string;
  shortName: string;
  title: string;
}

export function GettingStartedModal({
  isOpen,
  onClose,
}: GettingStartedModalProps) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [currentStep, setCurrentStep] = useState(0);
  const [mode, setMode] = useState<GuideMode>("readonly");
  const [dontShowAgain, setDontShowAgain] = useState<boolean>(() => {
    return localStorage.getItem(STORAGE_KEY_HIDE_GUIDE) === "true";
  });

  const steps: StepMeta[] = useMemo(
    () => [
      {
        id: "welcome",
        stepNum: 0,
        icon: "🚀",
        shortName: t("modals.gettingStarted.stepWelcome", undefined, "Welcome"),
        title: t(
          "modals.gettingStarted.stepWelcomeTitle",
          undefined,
          "Welcome to Seedarr",
        ),
      },
      {
        id: "client",
        stepNum: 1,
        icon: "📥",
        shortName: t(
          "modals.gettingStarted.stepClient",
          undefined,
          "Download Client",
        ),
        title: t(
          "modals.gettingStarted.stepClientTitle",
          undefined,
          "Add Download Client",
        ),
      },
      {
        id: "prowlarr",
        stepNum: 2,
        icon: "🔍",
        shortName: t(
          "modals.gettingStarted.stepProwlarr",
          undefined,
          "Prowlarr",
        ),
        title: t(
          "modals.gettingStarted.stepProwlarrTitle",
          undefined,
          "Add Indexer",
        ),
      },
      {
        id: "sonarr",
        stepNum: 3,
        icon: "📺",
        shortName: t("modals.gettingStarted.stepSonarr", undefined, "Sonarr"),
        title: t(
          "modals.gettingStarted.stepSonarrTitle",
          undefined,
          "Add Connection",
        ),
      },
      {
        id: "radarr",
        stepNum: 4,
        icon: "🎬",
        shortName: t("modals.gettingStarted.stepRadarr", undefined, "Radarr"),
        title: t(
          "modals.gettingStarted.stepRadarrTitle",
          undefined,
          "Add Connection",
        ),
      },
      {
        id: "lidarr",
        stepNum: 5,
        icon: "🎵",
        shortName: t("modals.gettingStarted.stepLidarr", undefined, "Lidarr"),
        title: t(
          "modals.gettingStarted.stepLidarrTitle",
          undefined,
          "Add Connection",
        ),
      },
      {
        id: "storage",
        stepNum: 6,
        icon: "💾",
        shortName: t("modals.gettingStarted.stepStorage", undefined, "Storage"),
        title: t(
          "modals.gettingStarted.stepStorageTitle",
          undefined,
          "Storage & Downloads",
        ),
      },
      {
        id: "finish",
        stepNum: 7,
        icon: "🎉",
        shortName: t(
          "modals.gettingStarted.stepFinished",
          undefined,
          "Finished",
        ),
        title: t(
          "modals.gettingStarted.stepFinishedTitle",
          undefined,
          "Setup Complete",
        ),
      },
    ],
    [t],
  );

  // Download Client Form State
  const [clientForm, setClientForm] = useState<
    Partial<DownloadClientDefinition>
  >({
    name: "My qBittorrent",
    clientType: "QBitTorrent",
    host: "localhost",
    port: 8080,
    useSsl: false,
    username: "",
    password: "",
    category: "",
    enable: true,
  });
  const [clientTestResult, setClientTestResult] =
    useState<DownloadClientTestResult | null>(null);
  const [clientSaved, setClientSaved] = useState(false);

  // Prowlarr Indexer Form State
  const [indexerForm, setIndexerForm] = useState<Partial<IndexerDefinition>>({
    name: "Prowlarr",
    indexerType: "Prowlarr",
    url: "https://prowlarr:9696",
    apiKey: "",
    apiPath: "/api",
    categories: "2000,5000",
    enable: true,
    enableRss: true,
    enableSearch: true,
  });
  const [indexerTestResult, setIndexerTestResult] =
    useState<IndexerTestResult | null>(null);
  const [indexerSaved, setIndexerSaved] = useState(false);

  // Sonarr Form State
  const [sonarrForm, setSonarrForm] = useState<Partial<ArrConnection>>({
    name: "Sonarr",
    arrType: "Sonarr",
    url: "http://localhost:8989",
    apiKey: "",
    enable: true,
    syncEnabled: true,
    enableAutomaticAdd: true,
    webhookEnabled: true,
    webhookHost: "",
  });
  const [sonarrTestResult, setSonarrTestResult] =
    useState<ArrTestResult | null>(null);
  const [sonarrSaved, setSonarrSaved] = useState(false);

  // Radarr Form State
  const [radarrForm, setRadarrForm] = useState<Partial<ArrConnection>>({
    name: "Radarr",
    arrType: "Radarr",
    url: "http://localhost:7878",
    apiKey: "",
    enable: true,
    syncEnabled: true,
    enableAutomaticAdd: true,
    webhookEnabled: true,
    webhookHost: "",
  });
  const [radarrTestResult, setRadarrTestResult] =
    useState<ArrTestResult | null>(null);
  const [radarrSaved, setRadarrSaved] = useState(false);

  // Lidarr Form State
  const [lidarrForm, setLidarrForm] = useState<Partial<ArrConnection>>({
    name: "Lidarr",
    arrType: "Lidarr",
    url: "http://localhost:8686",
    apiKey: "",
    enable: true,
    syncEnabled: true,
    enableAutomaticAdd: true,
    webhookEnabled: true,
    webhookHost: "",
  });
  const [lidarrTestResult, setLidarrTestResult] =
    useState<ArrTestResult | null>(null);
  const [lidarrSaved, setLidarrSaved] = useState(false);

  const { data: existingConnections } = useArrConnections();
  const updateArrMutation = useUpdateArrConnection();

  useEffect(() => {
    if (existingConnections && existingConnections.length > 0) {
      const sonarr = existingConnections.find(
        (c) => c.arrType.toLowerCase() === "sonarr",
      );
      if (sonarr) {
        setSonarrForm((prev) => ({ ...prev, ...sonarr }));
        setSonarrSaved(true);
      }
      const radarr = existingConnections.find(
        (c) => c.arrType.toLowerCase() === "radarr",
      );
      if (radarr) {
        setRadarrForm((prev) => ({ ...prev, ...radarr }));
        setRadarrSaved(true);
      }
      const lidarr = existingConnections.find(
        (c) => c.arrType.toLowerCase() === "lidarr",
      );
      if (lidarr) {
        setLidarrForm((prev) => ({ ...prev, ...lidarr }));
        setLidarrSaved(true);
      }
    }
  }, [existingConnections]);

  // Category & Storage Hooks / State
  const { data: categories } = useCategories();
  const { data: diskSpace } = useDiskSpace();
  const { data: generalConfig } = useGeneralConfig();
  const createCategoryMutation = useCreateCategory();
  const updateCategoryMutation = useUpdateCategory();
  const saveGeneralConfigMutation = useSaveGeneralConfig();

  const [storageForm, setStorageForm] = useState({
    defaultDownloadPath: "/downloads",
    completedPath: "/downloads/completed",
    watchFolderPath: "",
  });
  const [isValidatingPath, setIsValidatingPath] = useState(false);
  const [pathValidationResult, setPathValidationResult] = useState<{
    success: boolean;
    message?: string;
  } | null>(null);
  const [storageSaved, setStorageSaved] = useState(false);
  const [isSavingStorage, setIsSavingStorage] = useState(false);
  // Pre-fill storage paths if already configured in backend
  useEffect(() => {
    const defaultCat = categories?.find(
      (c) => c.isDefault || c.name.toLowerCase() === "default",
    );
    if (defaultCat?.savePath) {
      setStorageForm((prev) => ({
        ...prev,
        defaultDownloadPath: defaultCat.savePath || prev.defaultDownloadPath,
      }));
    }
  }, [categories]);

  useEffect(() => {
    if (generalConfig?.watchFolderPath) {
      setStorageForm((prev) => ({
        ...prev,
        watchFolderPath: generalConfig.watchFolderPath,
      }));
    }
  }, [generalConfig?.watchFolderPath]);

  // Per-step error banners
  const [clientError, setClientError] = useState<string | null>(null);
  const [indexerError, setIndexerError] = useState<string | null>(null);
  const [sonarrError, setSonarrError] = useState<string | null>(null);
  const [radarrError, setRadarrError] = useState<string | null>(null);
  const [lidarrError, setLidarrError] = useState<string | null>(null);
  const [storageError, setStorageError] = useState<string | null>(null);

  // API Mutations
  const testClientMutation = useTestDirectDownloadClient();
  const createClientMutation = useCreateDownloadClient();

  const testIndexerMutation = useTestDirectIndexer();
  const createIndexerMutation = useCreateIndexer();

  const testArrMutation = useTestDirectArrConnection();
  const createArrMutation = useCreateArrConnection();
  const isSavingArr =
    createArrMutation.isPending || updateArrMutation.isPending;

  const currentStepRef = useRef(currentStep);
  currentStepRef.current = currentStep;
  const dontShowAgainRef = useRef(dontShowAgain);
  dontShowAgainRef.current = dontShowAgain;

  const handleClose = useCallback(
    (_explicitDismissal = false) => {
      localStorage.setItem(STORAGE_KEY_HIDE_GUIDE, "true");
      setDontShowAgain(true);
      onClose();
    },
    [onClose],
  );

  useEffect(() => {
    if (!isOpen) return;
    apiClient
      .getSetupStatus()
      .then((status) => {
        if (status.isSetupCompleted) {
          localStorage.setItem(STORAGE_KEY_HIDE_GUIDE, "true");
          setDontShowAgain(true);
          onClose();
        }
      })
      .catch(() => {
        // ignore
      });
  }, [isOpen, onClose]);

  const handleFinish = async (targetPath?: string) => {
    localStorage.setItem(STORAGE_KEY_HIDE_GUIDE, "true");
    setDontShowAgain(true);
    try {
      await apiClient.completeSetup({});
    } catch {
      // ignore
    }
    handleClose(true);
    if (targetPath) {
      await navigate(targetPath);
    }
  };

  const modalRef = useFocusTrap<HTMLDivElement>({
    isOpen,
    onEscape: () => { handleClose(true); },
  });

  useModalRegistration({
    id: "getting-started-modal",
    isOpen,
    onClose: () => { handleClose(true); },
    modalRef,
  });

  if (!isOpen) return null;

  const handleDontShowChange = (checked: boolean) => {
    setDontShowAgain(checked);
    if (checked) {
      localStorage.setItem(STORAGE_KEY_HIDE_GUIDE, "true");
    } else {
      localStorage.setItem(STORAGE_KEY_HIDE_GUIDE, "false");
    }
  };

  const clearAllErrors = () => {
    setClientError(null);
    setIndexerError(null);
    setSonarrError(null);
    setRadarrError(null);
    setLidarrError(null);
    setStorageError(null);
  };

  const handleNext = () => {
    clearAllErrors();
    if (currentStep < steps.length - 1) {
      setCurrentStep((p) => p + 1);
    } else {
      localStorage.setItem(STORAGE_KEY_HIDE_GUIDE, "true");
      setDontShowAgain(true);
      void handleFinish();
    }
  };

  const handlePrev = () => {
    clearAllErrors();
    if (currentStep > 0) {
      setCurrentStep((p) => p - 1);
    }
  };

  const isReadOnly = mode === "readonly";

  // Client Defaults helper
  const clientDefaults: Record<string, { port: number }> = {
    QBitTorrent: { port: 8080 },
    Transmission: { port: 9091 },
    Deluge: { port: 8112 },
  };

  // Test Connection Handlers
  const handleTestClient = () => {
    setClientError(null);
    setClientTestResult(null);
    const validation = validateClientConfig(clientForm);
    if (!validation.valid) {
      setClientError(validation.error || "Invalid client configuration");
      return;
    }
    testClientMutation.mutate(clientForm, {
      onSuccess: (data) => { setClientTestResult(data); },
      onError: (err) => { setClientTestResult({ success: false, message: err.message }); },
    });
  };

  const handleSaveClient = () => {
    setClientError(null);
    const validation = validateClientConfig(clientForm);
    if (!validation.valid) {
      setClientError(validation.error || "Invalid client configuration");
      return;
    }
    createClientMutation.mutate(
      {
        ...clientForm,
        name:
          clientForm.name?.trim() ||
          clientForm.clientType ||
          t("modals.gettingStarted.stepClient", undefined, "Download Client"),
        implementation: `${clientForm.clientType || "QBitTorrent"}DownloadClient`,
        configContract: "DownloadClientDefinition",
      },
      {
        onSuccess: () => {
          setClientSaved(true);
          handleNext();
        },
        onError: (err) => {
          setClientError(
            err.message ||
              t(
                "modals.gettingStarted.saveClientFailed",
                undefined,
                "Failed to save download client. Please verify connection parameters.",
              ),
          );
        },
      },
    );
  };

  const handleTestIndexer = () => {
    setIndexerError(null);
    setIndexerTestResult(null);
    const validation = validateIndexerConfig(
      indexerForm,
      mode === "interactive",
    );
    if (!validation.valid) {
      setIndexerError(validation.error || "Invalid indexer configuration");
      return;
    }
    testIndexerMutation.mutate(indexerForm, {
      onSuccess: (data) => { setIndexerTestResult(data); },
      onError: (err) => { setIndexerTestResult({ success: false, message: err.message }); },
    });
  };

  const handleSaveIndexer = () => {
    setIndexerError(null);
    const validation = validateIndexerConfig(
      indexerForm,
      mode === "interactive",
    );
    if (!validation.valid) {
      setIndexerError(validation.error || "Invalid indexer configuration");
      return;
    }
    createIndexerMutation.mutate(
      {
        ...indexerForm,
        name: indexerForm.name?.trim() || "Prowlarr",
        implementation: `${indexerForm.indexerType || "Prowlarr"}Indexer`,
        configContract: "IndexerDefinition",
      },
      {
        onSuccess: () => {
          setIndexerSaved(true);
          handleNext();
        },
        onError: (err) => {
          setIndexerError(
            err.message ||
              t(
                "modals.gettingStarted.saveIndexerFailed",
                undefined,
                "Failed to save indexer. Please verify host and API key.",
              ),
          );
        },
      },
    );
  };

  const handleTestArr = (
    form: Partial<ArrConnection>,
    setResult: (res: ArrTestResult | null) => void,
    setError: (err: string | null) => void,
  ) => {
    setError(null);
    setResult(null);
    const validation = validateArrConfig(form, mode === "interactive");
    if (!validation.valid) {
      setError(validation.error || "Invalid connection configuration");
      return;
    }
    testArrMutation.mutate(form, {
      onSuccess: (data) => { setResult(data); },
      onError: (err) => { setResult({ success: false, message: err.message }); },
    });
  };

  const handleSaveArr = (
    form: Partial<ArrConnection>,
    setSaved: (saved: boolean) => void,
    setError: (err: string | null) => void,
    arrType: string,
  ) => {
    setError(null);
    const validation = validateArrConfig(form, mode === "interactive");
    if (!validation.valid) {
      setError(validation.error || `Invalid ${arrType} configuration`);
      return;
    }
    const payload = {
      ...form,
      arrType,
      name: form.name?.trim() || arrType,
      implementation: `${arrType}Connection`,
      configContract: "ArrConnectionDefinition",
    };

    if (payload.id) {
      updateArrMutation.mutate(payload as ArrConnection, {
        onSuccess: () => {
          setSaved(true);
          handleNext();
        },
        onError: (err) => {
          setError(
            err.message ||
              t(
                "modals.gettingStarted.saveArrFailed",
                undefined,
                `Failed to save ${arrType} connection. Please verify credentials.`,
              ),
          );
        },
      });
    } else {
      createArrMutation.mutate(
        payload,
        {
          onSuccess: () => {
            setSaved(true);
            handleNext();
          },
          onError: (err) => {
            setError(
              err.message ||
                t(
                  "modals.gettingStarted.saveArrFailed",
                  undefined,
                  `Failed to save ${arrType} connection. Please verify credentials.`,
                ),
            );
          },
        },
      );
    }
  };

  // Storage Handlers
  const handleValidateStoragePath = async () => {
    setPathValidationResult(null);
    setStorageError(null);
    const validation = validateStorageConfig(storageForm);
    if (!validation.valid) {
      setStorageError(validation.error || "Invalid storage path");
      return;
    }

    setIsValidatingPath(true);
    try {
      const res = await apiClient.post<{
        isValid: boolean;
        errorMessage?: string;
      }>("/filesystem/validate", {
        path: storageForm.defaultDownloadPath.trim(),
        testWrite: true,
      });
      if (res.isValid) {
        setPathValidationResult({
          success: true,
          message: `Directory verified: write permissions confirmed for "${storageForm.defaultDownloadPath.trim()}"`,
        });
      } else {
        setPathValidationResult({
          success: false,
          message:
            res.errorMessage ||
            "Directory is not writable or cannot be accessed.",
        });
      }
    } catch (err: unknown) {
      const msg = err instanceof Error ? err.message : "Validation failed or directory not found.";
      setPathValidationResult({
        success: false,
        message: msg,
      });
    } finally {
      setIsValidatingPath(false);
    }
  };

  const handleSaveStorage = async () => {
    setStorageError(null);
    const validation = validateStorageConfig(storageForm);
    if (!validation.valid) {
      setStorageError(validation.error || "Invalid storage configuration");
      return;
    }

    setIsSavingStorage(true);
    try {
      const defaultCat = categories?.find(
        (c) => c.isDefault || c.name.toLowerCase() === "default",
      );
      if (defaultCat) {
        await updateCategoryMutation.mutateAsync({
          id: defaultCat.id,
          data: {
            ...defaultCat,
            savePath: storageForm.defaultDownloadPath.trim(),
          },
        });
      } else {
        await createCategoryMutation.mutateAsync({
          name: "Default",
          savePath: storageForm.defaultDownloadPath.trim(),
          isDefault: true,
        });
      }

      if (storageForm.watchFolderPath.trim() && generalConfig) {
        await saveGeneralConfigMutation.mutateAsync({
          ...generalConfig,
          watchFolderEnabled: true,
          watchFolderPath: storageForm.watchFolderPath.trim(),
        });
      }

      setStorageSaved(true);
      handleNext();
    } catch (err: unknown) {
      const msg =
        err instanceof Error
          ? err.message
          : t(
              "modals.gettingStarted.saveStorageFailed",
              undefined,
              "Failed to save storage configuration.",
            );
      setStorageError(msg);
    } finally {
      setIsSavingStorage(false);
    }
  };

  // Helper for rendering connection test feedback alert
  const renderTestAlert = (
    isPending: boolean,
    result: { success: boolean; message?: string } | null,
    targetName: string,
  ) => {
    if (isPending) {
      return (
        <div
          style={{
            marginTop: "1rem",
            padding: "0.75rem 1rem",
            borderRadius: "6px",
            fontSize: "0.875rem",
            backgroundColor: "rgba(200, 168, 78, 0.12)",
            color: "var(--accent, #c8a84e)",
            border: "1px solid rgba(200, 168, 78, 0.35)",
            display: "flex",
            alignItems: "center",
            gap: "0.5rem",
          }}
        >
          <span>
            {t(
              "modals.gettingStarted.testingTo",
              { target: targetName },
              `Testing connection to ${targetName}...`,
            )}
          </span>
        </div>
      );
    }

    if (result) {
      return (
        <div
          style={{
            marginTop: "1rem",
            padding: "0.75rem 1rem",
            borderRadius: "6px",
            fontSize: "0.875rem",
            lineHeight: "1.4",
            display: "flex",
            alignItems: "flex-start",
            gap: "0.65rem",
            backgroundColor: result.success
              ? "rgba(40, 167, 69, 0.15)"
              : "rgba(220, 53, 69, 0.15)",
            color: result.success
              ? "var(--success, #28a745)"
              : "var(--danger, #dc3545)",
            border: `1px solid ${
              result.success
                ? "rgba(40, 167, 69, 0.35)"
                : "rgba(220, 53, 69, 0.35)"
            }`,
          }}
        >
          <span
            style={{ fontWeight: "bold", fontSize: "1.1rem", lineHeight: "1" }}
          >
            {result.success ? "✓" : "✕"}
          </span>
          <div style={{ flex: 1 }}>
            <div style={{ fontWeight: 600 }}>
              {result.success
                ? t(
                    "modals.gettingStarted.connectionSuccess",
                    undefined,
                    "Connection Successful",
                  )
                : t(
                    "modals.gettingStarted.connectionFailed",
                    undefined,
                    "Connection Failed",
                  )}
            </div>
            {result.message && (
              <div
                style={{
                  marginTop: "0.25rem",
                  opacity: 0.95,
                  wordBreak: "break-word",
                }}
              >
                {result.message}
              </div>
            )}
          </div>
        </div>
      );
    }

    return null;
  };

  const renderErrorBanner = (error: string | null) => {
    if (!error) return null;
    return (
      <div
        role="alert"
        aria-live="assertive"
        style={{
          marginTop: "1rem",
          padding: "0.75rem 1rem",
          borderRadius: "6px",
          fontSize: "0.875rem",
          lineHeight: "1.4",
          display: "flex",
          alignItems: "flex-start",
          gap: "0.65rem",
          backgroundColor: "rgba(220, 53, 69, 0.15)",
          color: "var(--danger, #dc3545)",
          border: "1px solid rgba(220, 53, 69, 0.35)",
        }}
      >
        <span
          style={{ fontWeight: "bold", fontSize: "1.1rem", lineHeight: "1" }}
        >
          ✕
        </span>
        <div style={{ flex: 1 }}>
          <div style={{ fontWeight: 600 }}>
            {t(
              "modals.gettingStarted.validationErrorTitle",
              undefined,
              "Configuration Error",
            )}
          </div>
          <div
            style={{
              marginTop: "0.25rem",
              opacity: 0.95,
              wordBreak: "break-word",
            }}
          >
            {error}
          </div>
        </div>
      </div>
    );
  };

  return (
    <div
      ref={modalRef}
      className="modal-overlay"
      role="button"
      tabIndex={0}
      aria-modal="true"
      aria-labelledby="getting-started-modal-title"
      style={{
        position: "fixed",
        top: 0,
        left: 0,
        right: 0,
        bottom: 0,
        backgroundColor: "var(--overlay, rgba(0, 0, 0, 0.75))",
        backdropFilter: "blur(6px)",
        WebkitBackdropFilter: "blur(6px)",
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        zIndex: 9999,
        padding: "1rem",
      }}
      onClick={(e) => {
        if (e.target === e.currentTarget) handleClose(true);
      }}
      onKeyDown={(e) => {
        if (e.key === "Enter" || e.key === " ") {
          if (e.target === e.currentTarget) {
            e.preventDefault();
            handleClose(true);
          }
        }
      }}
    >
      <div
        className="modal"
        role="button"
        tabIndex={0}
        onClick={(e) => { e.stopPropagation(); }}
        onKeyDown={(e) => {
          if (e.key === "Enter" || e.key === " ") {
            e.stopPropagation();
          }
        }}
        style={{
          maxWidth: 540,
          width: "92vw",
          maxHeight: "90vh",
          overflowY: "auto",
          backgroundColor: "var(--bg-secondary, #2a2620)",
          borderRadius: "8px",
          boxShadow: "0 16px 40px rgba(0, 0, 0, 0.7)",
          border: "1px solid var(--border-light)",
          padding: "1.5rem",
          display: "flex",
          flexDirection: "column",
        }}
      >
        <h2
          id="getting-started-modal-title"
          style={{
            position: "absolute",
            width: "1px",
            height: "1px",
            padding: 0,
            margin: "-1px",
            overflow: "hidden",
            clip: "rect(0, 0, 0, 0)",
            whiteSpace: "nowrap",
            border: 0,
          }}
        >
          {t(
            "modals.gettingStarted.title",
            undefined,
            "Getting Started Setup Guide",
          )}
        </h2>
        {/* Top Header Controls: Mode Selector & Close Button */}
        <div
          style={{
            display: "flex",
            justifyContent: "space-between",
            alignItems: "center",
            marginBottom: "1rem",
          }}
        >
          {/* Mode Selector */}
          <div
            style={{
              display: "inline-flex",
              background: "var(--bg-primary, #18181f)",
              padding: "2px",
              borderRadius: "20px",
              border: "1px solid var(--border-light)",
              fontSize: "0.75rem",
            }}
          >
            <button
              type="button"
              onClick={() => { setMode("readonly"); }}
              style={{
                background:
                  mode === "readonly"
                    ? "var(--accent, #c8a84e)"
                    : "transparent",
                color: mode === "readonly" ? "#000" : "var(--text-muted, #aaa)",
                border: "none",
                padding: "3px 10px",
                borderRadius: "16px",
                fontWeight: mode === "readonly" ? 600 : 400,
                cursor: "pointer",
              }}
              title={t(
                "modals.gettingStarted.guideMode",
                undefined,
                "Tour mode with example preview",
              )}
            >
              👁️{" "}
              {t(
                "modals.gettingStarted.guideMode",
                undefined,
                "Tour / Example",
              )}
            </button>
            <button
              type="button"
              onClick={() => { setMode("interactive"); }}
              style={{
                background:
                  mode === "interactive"
                    ? "var(--accent, #c8a84e)"
                    : "transparent",
                color:
                  mode === "interactive" ? "#000" : "var(--text-muted, #aaa)",
                border: "none",
                padding: "3px 10px",
                borderRadius: "16px",
                fontWeight: mode === "interactive" ? 600 : 400,
                cursor: "pointer",
              }}
              title={t(
                "modals.gettingStarted.liveSetupMode",
                undefined,
                "Live setup to test and save credentials",
              )}
            >
              ⚡{" "}
              {t(
                "modals.gettingStarted.liveSetupMode",
                undefined,
                "Live Setup",
              )}
            </button>
          </div>

          {/* Right Controls: Language Selector & Close Button */}
          <div style={{ display: "flex", alignItems: "center", gap: "0.5rem" }}>
            <LanguageSelector />
            <button
              type="button"
              className="btn btn-outline"
              style={{
                padding: "0.2rem 0.5rem",
                fontSize: "0.85rem",
                borderRadius: "4px",
                lineHeight: 1,
              }}
              onClick={() => { handleClose(true); }}
              title={t(
                "modals.gettingStarted.close",
                undefined,
                "Close Setup Guide (Esc)",
              )}
            >
              ✕
            </button>
          </div>
        </div>

        {/* Step Indicator Breadcrumbs */}
        <div
          style={{
            display: "flex",
            alignItems: "center",
            justifyContent: "space-between",
            marginBottom: "1.25rem",
            paddingBottom: "0.75rem",
            borderBottom: "1px solid var(--border-light)",
            gap: "0.25rem",
            overflowX: "auto",
          }}
        >
          {steps.map((s, idx) => {
            const isActive = idx === currentStep;
            const isCompleted = idx < currentStep;
            return (
              <button
                key={s.id}
                type="button"
                onClick={() => { setCurrentStep(idx); }}
                style={{
                  background: isActive
                    ? "var(--accent, #c8a84e)"
                    : isCompleted
                      ? "rgba(255, 255, 255, 0.08)"
                      : "transparent",
                  color: isActive
                    ? "#000"
                    : isCompleted
                      ? "var(--text-primary)"
                      : "var(--text-muted)",
                  border: "none",
                  borderRadius: "12px",
                  padding: "0.35rem 0.75rem",
                  fontSize: "0.8rem",
                  fontWeight: 600,
                  cursor: "pointer",
                  display: "inline-flex",
                  alignItems: "center",
                  gap: "0.35rem",
                  whiteSpace: "nowrap",
                  transition: "all 0.15s ease",
                }}
              >
                <span>{s.icon}</span>
                <span>{s.title}</span>
              </button>
            );
          })}
        </div>

        {/* ========================================================================= */}
        {/* Step 0: Welcome / Overview */}
        {/* ========================================================================= */}
        {currentStep === 0 && (
          <div style={{ display: "flex", flexDirection: "column", flex: 1 }}>
            <h3
              className="modal-title"
              style={{
                fontSize: "1.25rem",
                fontWeight: 700,
                color: "var(--accent, #c8a84e)",
                marginBottom: "0.75rem",
              }}
            >
              🚀{" "}
              {t(
                "modals.gettingStarted.welcomeTitle",
                undefined,
                "Welcome to Seedarr!",
              )}
            </h3>

            <p
              style={{
                fontSize: "0.9rem",
                lineHeight: 1.6,
                color: "var(--text-secondary)",
                marginBottom: "1.25rem",
              }}
            >
              {t(
                "modals.gettingStarted.welcomeBody",
                undefined,
                "Seedarr is an integrated, ultra-lightweight BitTorrent client designed for high-performance private and public seeding, automation, cross-platform *arr management, and granular bandwidth orchestration.",
              )}
            </p>

            <div
              style={{
                display: "flex",
                flexDirection: "column",
                gap: "0.75rem",
                textAlign: "left",
                backgroundColor: "var(--bg-secondary)",
                padding: "1rem",
                borderRadius: "6px",
                border: "1px solid var(--border-light)",
                marginBottom: "1.5rem",
                fontSize: "0.85rem",
              }}
            >
              <div>
                <strong>
                  {t(
                    "modals.gettingStarted.welcomeAgent",
                    undefined,
                    "1. Download Agent: Captures downloads & monitors torrent swarms.",
                  )}
                </strong>
              </div>
              <div>
                <strong>
                  {t(
                    "modals.gettingStarted.welcomeProwlarr",
                    undefined,
                    "2. Prowlarr: Syncs indexers and trackers automatically.",
                  )}
                </strong>
              </div>
              <div>
                <strong>
                  {t(
                    "modals.gettingStarted.welcomeArr",
                    undefined,
                    "3. Sonarr / Radarr / Lidarr: Connects TV, movies, and music libraries.",
                  )}
                </strong>
              </div>
              <div>
                <strong>
                  {t(
                    "modals.gettingStarted.welcomeStorage",
                    undefined,
                    "4. Storage & Downloads: Verifies payload directories and write permissions.",
                  )}
                </strong>
              </div>
            </div>

            {/* Language Choice Selection Row */}
            <div
              style={{
                display: "inline-flex",
                alignItems: "center",
                gap: "0.5rem",
                marginBottom: "1.5rem",
                padding: "0.3rem 0.75rem",
                backgroundColor: "var(--bg-secondary, rgba(0, 0, 0, 0.2))",
                borderRadius: "6px",
                border: "1px solid var(--border-light)",
              }}
            >
              <span
                style={{
                  fontSize: "0.8rem",
                  color: "var(--text-muted, #aaa)",
                }}
              >
                🌐 {t("modals.gettingStarted.language", undefined, "Language:")}
              </span>
              <LanguageSelector />
            </div>

            <div
              style={{
                display: "flex",
                justifyContent: "center",
                gap: "0.75rem",
              }}
            >
              <button
                type="button"
                className="btn btn-primary btn-small"
                onClick={() => {
                  setMode("readonly");
                  setCurrentStep(1);
                }}
                style={{ padding: "0.45rem 1.25rem" }}
              >
                {t(
                  "modals.gettingStarted.startExampleTour",
                  undefined,
                  "Start Example Tour →",
                )}
              </button>
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={() => {
                  setMode("interactive");
                  setCurrentStep(1);
                }}
                style={{ padding: "0.45rem 1.25rem" }}
              >
                ⚡{" "}
                {t(
                  "modals.gettingStarted.startLiveSetup",
                  undefined,
                  "Start Live Setup",
                )}
              </button>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 1: Download Client Form */}
        {/* ========================================================================= */}
        {currentStep === 1 && (
          <div>
            <h3
              className="modal-title"
              style={{
                fontSize: "1.25rem",
                fontWeight: 700,
                color: "var(--accent, #c8a84e)",
                marginBottom: "0.75rem",
              }}
            >
              📥{" "}
              {t(
                "modals.gettingStarted.step1Title",
                undefined,
                "Add Download Client",
              )}
            </h3>
            <TextInput
              label={t("modals.gettingStarted.name", undefined, "Name")}
              value={clientForm.name || ""}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({ ...clientForm, name: v });
              }}
              placeholder="My qBittorrent"
              disabled={isReadOnly}
            />
            <SelectInput
              label={t(
                "modals.gettingStarted.clientType",
                undefined,
                "Client Type",
              )}
              value={clientForm.clientType || "QBitTorrent"}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({
                  ...clientForm,
                  clientType: v,
                  port: ownValue(clientDefaults, v)?.port || clientForm.port || 8080,
                });
              }}
              options={[
                { value: "QBitTorrent", label: "qBittorrent" },
                { value: "Transmission", label: "Transmission" },
                { value: "Deluge", label: "Deluge" },
              ]}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.host", undefined, "Host")}
              value={clientForm.host || ""}
              onChange={(v) => {
                setClientError(null);
                setClientTestResult(null);
                setClientForm({ ...clientForm, host: v });
              }}
              placeholder="localhost"
              disabled={isReadOnly}
            />
            <NumberInput
              label={t("modals.gettingStarted.port", undefined, "Port")}
              value={clientForm.port || 8080}
              onChange={(v) => {
                setClientError(null);
                setClientTestResult(null);
                setClientForm({ ...clientForm, port: v });
              }}
              min={1}
              max={65535}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.useSsl", undefined, "Use SSL")}
              checked={clientForm.useSsl ?? false}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({ ...clientForm, useSsl: v });
              }}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.username", undefined, "Username")}
              value={clientForm.username || ""}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({ ...clientForm, username: v });
              }}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.password", undefined, "Password")}
              value={isReadOnly ? "••••••••••••" : clientForm.password || ""}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({ ...clientForm, password: v });
              }}
              type="password"
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.category", undefined, "Category")}
              value={clientForm.category || ""}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({ ...clientForm, category: v });
              }}
              hint={t(
                "modals.gettingStarted.categoryHint",
                undefined,
                "Filter by category",
              )}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.enabled", undefined, "Enabled")}
              checked={clientForm.enable ?? true}
              onChange={(v) => {
                setClientTestResult(null);
                setClientForm({ ...clientForm, enable: v });
              }}
              disabled={isReadOnly}
            />

            {renderTestAlert(
              testClientMutation.isPending,
              clientTestResult,
              clientForm.host || "client",
            )}

            {renderErrorBanner(clientError)}

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                marginTop: "1.5rem",
              }}
            >
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={handleTestClient}
                disabled={testClientMutation.isPending || isReadOnly}
              >
                {testClientMutation.isPending
                  ? t("modals.gettingStarted.testing", undefined, "Testing...")
                  : t(
                      "modals.gettingStarted.testConnection",
                      undefined,
                      "Test Connection",
                    )}
              </button>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <button
                  type="button"
                  className="btn btn-outline btn-small"
                  onClick={handlePrev}
                >
                  {t("modals.gettingStarted.previous", undefined, "Previous")}
                </button>
                {mode === "interactive" ? (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleSaveClient}
                    disabled={createClientMutation.isPending}
                  >
                    {createClientMutation.isPending
                      ? t(
                          "modals.gettingStarted.saving",
                          undefined,
                          "Saving...",
                        )
                      : clientSaved
                        ? t(
                            "modals.gettingStarted.savedNext",
                            undefined,
                            "Saved ✓ Next",
                          )
                        : t(
                            "modals.gettingStarted.saveAndNext",
                            undefined,
                            "Save & Next",
                          )}
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleNext}
                  >
                    {t("modals.gettingStarted.next", undefined, "Next")}
                  </button>
                )}
              </div>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 2: Prowlarr Indexer Form */}
        {/* ========================================================================= */}
        {currentStep === 2 && (
          <div>
            <h3
              className="modal-title"
              style={{
                fontSize: "1.25rem",
                fontWeight: 700,
                color: "var(--accent, #c8a84e)",
                marginBottom: "0.75rem",
              }}
            >
              🔍{" "}
              {t("modals.gettingStarted.step2Title", undefined, "Add Indexer")}
            </h3>
            <TextInput
              label={t("modals.gettingStarted.name", undefined, "Name")}
              value={indexerForm.name || ""}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, name: v });
              }}
              placeholder="Prowlarr"
              disabled={isReadOnly}
            />
            <SelectInput
              label={t("modals.gettingStarted.type", undefined, "Type")}
              value={indexerForm.indexerType || "Prowlarr"}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({
                  ...indexerForm,
                  indexerType: v,
                });
              }}
              options={[
                { value: "Prowlarr", label: "Prowlarr" },
                { value: "Torznab", label: "Torznab" },
                { value: "Newznab", label: "Newznab" },
              ]}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.url", undefined, "URL")}
              value={indexerForm.url || ""}
              onChange={(v) => {
                setIndexerError(null);
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, url: v });
              }}
              placeholder="https://prowlarr:9696"
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.apiKey", undefined, "API Key")}
              value={
                isReadOnly
                  ? "••••••••••••••••••••••••••••••••"
                  : indexerForm.apiKey || ""
              }
              onChange={(v) => {
                setIndexerError(null);
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, apiKey: v });
              }}
              type="password"
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.apiPath", undefined, "API Path")}
              value={indexerForm.apiPath || "/api"}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, apiPath: v });
              }}
              placeholder="/api"
              disabled={isReadOnly}
            />
            <TextInput
              label={t(
                "modals.gettingStarted.categories",
                undefined,
                "Categories",
              )}
              value={indexerForm.categories || ""}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, categories: v });
              }}
              placeholder="2000,5000"
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.enable", undefined, "Enable")}
              checked={indexerForm.enable ?? true}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, enable: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.enableRss", undefined, "RSS")}
              checked={indexerForm.enableRss ?? true}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, enableRss: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.enableSearch",
                undefined,
                "Search",
              )}
              checked={indexerForm.enableSearch ?? true}
              onChange={(v) => {
                setIndexerTestResult(null);
                setIndexerForm({ ...indexerForm, enableSearch: v });
              }}
              disabled={isReadOnly}
            />

            {renderTestAlert(
              testIndexerMutation.isPending,
              indexerTestResult,
              indexerForm.url || "Prowlarr",
            )}

            {renderErrorBanner(indexerError)}

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                marginTop: "1.5rem",
              }}
            >
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={handleTestIndexer}
                disabled={testIndexerMutation.isPending || isReadOnly}
              >
                {testIndexerMutation.isPending
                  ? t("modals.gettingStarted.testing", undefined, "Testing...")
                  : t(
                      "modals.gettingStarted.testConnection",
                      undefined,
                      "Test Connection",
                    )}
              </button>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <button
                  type="button"
                  className="btn btn-outline btn-small"
                  onClick={handlePrev}
                >
                  {t("modals.gettingStarted.previous", undefined, "Previous")}
                </button>
                {mode === "interactive" ? (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleSaveIndexer}
                    disabled={createIndexerMutation.isPending}
                  >
                    {createIndexerMutation.isPending
                      ? t(
                          "modals.gettingStarted.saving",
                          undefined,
                          "Saving...",
                        )
                      : indexerSaved
                        ? t(
                            "modals.gettingStarted.savedNext",
                            undefined,
                            "Saved ✓ Next",
                          )
                        : t(
                            "modals.gettingStarted.saveAndNext",
                            undefined,
                            "Save & Next",
                          )}
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleNext}
                  >
                    {t("modals.gettingStarted.next", undefined, "Next")}
                  </button>
                )}
              </div>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 3: Sonarr Connection Form */}
        {/* ========================================================================= */}
        {currentStep === 3 && (
          <div>
            <TextInput
              label={t("modals.gettingStarted.name", undefined, "Name")}
              value={sonarrForm.name || ""}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, name: v });
              }}
              placeholder="Sonarr"
              disabled={isReadOnly}
            />
            <SelectInput
              label={t("modals.gettingStarted.type", undefined, "Type")}
              value={sonarrForm.arrType || "Sonarr"}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, arrType: v });
              }}
              options={[
                { value: "Sonarr", label: "Sonarr" },
                { value: "Radarr", label: "Radarr" },
                { value: "Lidarr", label: "Lidarr" },
              ]}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.url", undefined, "URL")}
              value={sonarrForm.url || ""}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, url: v });
              }}
              placeholder="http://localhost:8989"
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.apiKey", undefined, "API Key")}
              value={
                isReadOnly
                  ? "••••••••••••••••••••••••••••••••"
                  : sonarrForm.apiKey || ""
              }
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, apiKey: v });
              }}
              type="password"
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.enableConnection",
                undefined,
                "Enable Connection",
              )}
              checked={sonarrForm.enable ?? true}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, enable: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.syncEnabled",
                undefined,
                "Sync Enabled",
              )}
              checked={sonarrForm.syncEnabled ?? true}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, syncEnabled: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.autoAdd", undefined, "Auto Add")}
              checked={sonarrForm.enableAutomaticAdd ?? true}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, enableAutomaticAdd: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.webhook", undefined, "Webhook")}
              checked={sonarrForm.webhookEnabled ?? true}
              onChange={(v) => {
                setSonarrTestResult(null);
                setSonarrForm({ ...sonarrForm, webhookEnabled: v });
              }}
              disabled={isReadOnly}
            />
            {sonarrForm.webhookEnabled !== false && (
              <TextInput
                label={t(
                  "modals.gettingStarted.webhookHost",
                  undefined,
                  "Webhook Host",
                )}
                value={sonarrForm.webhookHost || ""}
                onChange={(v) => {
                  setSonarrTestResult(null);
                  setSonarrForm({ ...sonarrForm, webhookHost: v });
                }}
                placeholder="seedarr"
                hint={t(
                  "modals.gettingStarted.webhookHostHint",
                  undefined,
                  "Hostname or IP for *arr to reach Seedarr (leave empty to use default)",
                )}
                disabled={isReadOnly}
              />
            )}

            {renderTestAlert(
              testArrMutation.isPending,
              sonarrTestResult,
              sonarrForm.url || "Sonarr",
            )}

            {renderErrorBanner(sonarrError)}

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                marginTop: "1.5rem",
              }}
            >
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={() => { handleTestArr(sonarrForm, setSonarrTestResult, setSonarrError); }
                }
                disabled={testArrMutation.isPending || isReadOnly}
              >
                {testArrMutation.isPending
                  ? t("modals.gettingStarted.testing", undefined, "Testing...")
                  : t(
                      "modals.gettingStarted.testConnection",
                      undefined,
                      "Test Connection",
                    )}
              </button>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <button
                  type="button"
                  className="btn btn-outline btn-small"
                  onClick={handlePrev}
                >
                  {t("modals.gettingStarted.previous", undefined, "Previous")}
                </button>
                {mode === "interactive" ? (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={() => { handleSaveArr(
                        sonarrForm,
                        setSonarrSaved,
                        setSonarrError,
                        "Sonarr",
                      ); }
                    }
                    disabled={isSavingArr}
                  >
                    {isSavingArr
                      ? t(
                          "modals.gettingStarted.saving",
                          undefined,
                          "Saving...",
                        )
                      : sonarrSaved
                        ? t(
                            "modals.gettingStarted.savedNext",
                            undefined,
                            "Saved ✓ Next",
                          )
                        : t(
                            "modals.gettingStarted.saveAndNext",
                            undefined,
                            "Save & Next",
                          )}
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleNext}
                  >
                    {t("modals.gettingStarted.next", undefined, "Next")}
                  </button>
                )}
              </div>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 4: Radarr Connection Form */}
        {/* ========================================================================= */}
        {currentStep === 4 && (
          <div>
            <TextInput
              label={t("modals.gettingStarted.name", undefined, "Name")}
              value={radarrForm.name || ""}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, name: v });
              }}
              placeholder="Radarr"
              disabled={isReadOnly}
            />
            <SelectInput
              label={t("modals.gettingStarted.type", undefined, "Type")}
              value={radarrForm.arrType || "Radarr"}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, arrType: v });
              }}
              options={[
                { value: "Sonarr", label: "Sonarr" },
                { value: "Radarr", label: "Radarr" },
                { value: "Lidarr", label: "Lidarr" },
              ]}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.url", undefined, "URL")}
              value={radarrForm.url || ""}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, url: v });
              }}
              placeholder="http://localhost:7878"
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.apiKey", undefined, "API Key")}
              value={
                isReadOnly
                  ? "••••••••••••••••••••••••••••••••"
                  : radarrForm.apiKey || ""
              }
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, apiKey: v });
              }}
              type="password"
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.enableConnection",
                undefined,
                "Enable Connection",
              )}
              checked={radarrForm.enable ?? true}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, enable: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.syncEnabled",
                undefined,
                "Sync Enabled",
              )}
              checked={radarrForm.syncEnabled ?? true}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, syncEnabled: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.autoAdd", undefined, "Auto Add")}
              checked={radarrForm.enableAutomaticAdd ?? true}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, enableAutomaticAdd: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.webhook", undefined, "Webhook")}
              checked={radarrForm.webhookEnabled ?? true}
              onChange={(v) => {
                setRadarrTestResult(null);
                setRadarrForm({ ...radarrForm, webhookEnabled: v });
              }}
              disabled={isReadOnly}
            />
            {radarrForm.webhookEnabled !== false && (
              <TextInput
                label={t(
                  "modals.gettingStarted.webhookHost",
                  undefined,
                  "Webhook Host",
                )}
                value={radarrForm.webhookHost || ""}
                onChange={(v) => {
                  setRadarrTestResult(null);
                  setRadarrForm({ ...radarrForm, webhookHost: v });
                }}
                placeholder="seedarr"
                hint={t(
                  "modals.gettingStarted.webhookHostHint",
                  undefined,
                  "Hostname or IP for *arr to reach Seedarr (leave empty to use default)",
                )}
                disabled={isReadOnly}
              />
            )}

            {renderTestAlert(
              testArrMutation.isPending,
              radarrTestResult,
              radarrForm.url || "Radarr",
            )}

            {renderErrorBanner(radarrError)}

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                marginTop: "1.5rem",
              }}
            >
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={() => { handleTestArr(radarrForm, setRadarrTestResult, setRadarrError); }
                }
                disabled={testArrMutation.isPending || isReadOnly}
              >
                {testArrMutation.isPending
                  ? t("modals.gettingStarted.testing", undefined, "Testing...")
                  : t(
                      "modals.gettingStarted.testConnection",
                      undefined,
                      "Test Connection",
                    )}
              </button>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <button
                  type="button"
                  className="btn btn-outline btn-small"
                  onClick={handlePrev}
                >
                  {t("modals.gettingStarted.previous", undefined, "Previous")}
                </button>
                {mode === "interactive" ? (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={() => { handleSaveArr(
                        radarrForm,
                        setRadarrSaved,
                        setRadarrError,
                        "Radarr",
                      ); }
                    }
                    disabled={isSavingArr}
                  >
                    {isSavingArr
                      ? t(
                          "modals.gettingStarted.saving",
                          undefined,
                          "Saving...",
                        )
                      : radarrSaved
                        ? t(
                            "modals.gettingStarted.savedNext",
                            undefined,
                            "Saved ✓ Next",
                          )
                        : t(
                            "modals.gettingStarted.saveAndNext",
                            undefined,
                            "Save & Next",
                          )}
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleNext}
                  >
                    {t("modals.gettingStarted.next", undefined, "Next")}
                  </button>
                )}
              </div>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 5: Lidarr Connection Form */}
        {/* ========================================================================= */}
        {currentStep === 5 && (
          <div>
            <TextInput
              label={t("modals.gettingStarted.name", undefined, "Name")}
              value={lidarrForm.name || ""}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, name: v });
              }}
              placeholder="Lidarr"
              disabled={isReadOnly}
            />
            <SelectInput
              label={t("modals.gettingStarted.type", undefined, "Type")}
              value={lidarrForm.arrType || "Lidarr"}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, arrType: v });
              }}
              options={[
                { value: "Sonarr", label: "Sonarr" },
                { value: "Radarr", label: "Radarr" },
                { value: "Lidarr", label: "Lidarr" },
              ]}
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.url", undefined, "URL")}
              value={lidarrForm.url || ""}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, url: v });
              }}
              placeholder="http://localhost:8686"
              disabled={isReadOnly}
            />
            <TextInput
              label={t("modals.gettingStarted.apiKey", undefined, "API Key")}
              value={
                isReadOnly
                  ? "••••••••••••••••••••••••••••••••"
                  : lidarrForm.apiKey || ""
              }
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, apiKey: v });
              }}
              type="password"
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.enableConnection",
                undefined,
                "Enable Connection",
              )}
              checked={lidarrForm.enable ?? true}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, enable: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t(
                "modals.gettingStarted.syncEnabled",
                undefined,
                "Sync Enabled",
              )}
              checked={lidarrForm.syncEnabled ?? true}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, syncEnabled: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.autoAdd", undefined, "Auto Add")}
              checked={lidarrForm.enableAutomaticAdd ?? true}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, enableAutomaticAdd: v });
              }}
              disabled={isReadOnly}
            />
            <Toggle
              label={t("modals.gettingStarted.webhook", undefined, "Webhook")}
              checked={lidarrForm.webhookEnabled ?? true}
              onChange={(v) => {
                setLidarrTestResult(null);
                setLidarrForm({ ...lidarrForm, webhookEnabled: v });
              }}
              disabled={isReadOnly}
            />
            {lidarrForm.webhookEnabled !== false && (
              <TextInput
                label={t(
                  "modals.gettingStarted.webhookHost",
                  undefined,
                  "Webhook Host",
                )}
                value={lidarrForm.webhookHost || ""}
                onChange={(v) => {
                  setLidarrTestResult(null);
                  setLidarrForm({ ...lidarrForm, webhookHost: v });
                }}
                placeholder="seedarr"
                hint={t(
                  "modals.gettingStarted.webhookHostHint",
                  undefined,
                  "Hostname or IP for *arr to reach Seedarr (leave empty to use default)",
                )}
                disabled={isReadOnly}
              />
            )}

            {renderTestAlert(
              testArrMutation.isPending,
              lidarrTestResult,
              lidarrForm.url || "Lidarr",
            )}

            {renderErrorBanner(lidarrError)}

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                marginTop: "1.5rem",
              }}
            >
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={() => { handleTestArr(lidarrForm, setLidarrTestResult, setLidarrError); }
                }
                disabled={testArrMutation.isPending || isReadOnly}
              >
                {testArrMutation.isPending
                  ? t("modals.gettingStarted.testing", undefined, "Testing...")
                  : t(
                      "modals.gettingStarted.testConnection",
                      undefined,
                      "Test Connection",
                    )}
              </button>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <button
                  type="button"
                  className="btn btn-outline btn-small"
                  onClick={handlePrev}
                >
                  {t("modals.gettingStarted.previous", undefined, "Previous")}
                </button>
                {mode === "interactive" ? (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={() => { handleSaveArr(
                        lidarrForm,
                        setLidarrSaved,
                        setLidarrError,
                        "Lidarr",
                      ); }
                    }
                    disabled={isSavingArr}
                  >
                    {isSavingArr
                      ? t(
                          "modals.gettingStarted.saving",
                          undefined,
                          "Saving...",
                        )
                      : lidarrSaved
                        ? t(
                            "modals.gettingStarted.savedNext",
                            undefined,
                            "Saved ✓ Next",
                          )
                        : t(
                            "modals.gettingStarted.saveAndNext",
                            undefined,
                            "Save & Next",
                          )}
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleNext}
                  >
                    {t("modals.gettingStarted.next", undefined, "Next")}
                  </button>
                )}
              </div>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 6: Storage & Downloads Form */}
        {/* ========================================================================= */}
        {currentStep === 6 && (
          <div>
            <h3
              className="modal-title"
              style={{
                fontSize: "1.25rem",
                fontWeight: 700,
                color: "var(--accent, #c8a84e)",
                marginBottom: "0.75rem",
              }}
            >
              💾{" "}
              {t(
                "modals.gettingStarted.stepStorageTitle",
                undefined,
                "Storage & Downloads Configuration",
              )}
            </h3>
            <p
              style={{
                fontSize: "0.85rem",
                color: "var(--text-secondary)",
                marginBottom: "1rem",
                lineHeight: 1.5,
              }}
            >
              {t(
                "modals.gettingStarted.storageDescription",
                undefined,
                "Configure your default download directory and optional completed payload destination. Seedarr validates write permissions before saving to avoid runtime failures.",
              )}
            </p>

            <TextInput
              label={t(
                "modals.gettingStarted.defaultDownloadPath",
                undefined,
                "Default Download Directory",
              )}
              value={storageForm.defaultDownloadPath || ""}
              onChange={(v) => {
                setStorageError(null);
                setPathValidationResult(null);
                setStorageForm({ ...storageForm, defaultDownloadPath: v });
              }}
              placeholder="/downloads"
              hint={t(
                "modals.gettingStarted.defaultDownloadPathHint",
                undefined,
                "Absolute path where torrent payloads are actively downloaded",
              )}
              disabled={isReadOnly}
            />

            <TextInput
              label={t(
                "modals.gettingStarted.completedPath",
                undefined,
                "Completed Downloads Directory (Optional)",
              )}
              value={storageForm.completedPath || ""}
              onChange={(v) => {
                setStorageError(null);
                setPathValidationResult(null);
                setStorageForm({ ...storageForm, completedPath: v });
              }}
              placeholder="/downloads/completed"
              hint={t(
                "modals.gettingStarted.completedPathHint",
                undefined,
                "Target directory to relocate completed torrents for post-processing",
              )}
              disabled={isReadOnly}
            />

            <TextInput
              label={t(
                "modals.gettingStarted.watchFolderPath",
                undefined,
                "Watch Folder Path (Optional)",
              )}
              value={storageForm.watchFolderPath || ""}
              onChange={(v) => {
                setStorageError(null);
                setPathValidationResult(null);
                setStorageForm({ ...storageForm, watchFolderPath: v });
              }}
              placeholder="/downloads/watch"
              hint={t(
                "modals.gettingStarted.watchFolderPathHint",
                undefined,
                "Filesystem directory monitored for new .torrent files",
              )}
              disabled={isReadOnly}
            />

            {diskSpace && diskSpace.length > 0 && (
              <div style={{ marginTop: "0.75rem", marginBottom: "0.75rem" }}>
                <div
                  style={{
                    fontSize: "0.8rem",
                    fontWeight: 600,
                    color: "var(--text-secondary)",
                    marginBottom: "0.35rem",
                  }}
                >
                  {t(
                    "modals.gettingStarted.detectedVolumes",
                    undefined,
                    "Detected Storage Volumes:",
                  )}
                </div>
                <div
                  style={{ display: "flex", flexWrap: "wrap", gap: "0.4rem" }}
                >
                  {diskSpace.map((d, idx) => (
                    <div
                      key={idx}
                      style={{
                        fontSize: "0.75rem",
                        padding: "0.25rem 0.5rem",
                        borderRadius: "4px",
                        backgroundColor: "rgba(255, 255, 255, 0.05)",
                        border: "1px solid var(--border-light)",
                        color: "var(--text-secondary)",
                      }}
                    >
                      <strong>{d.path}</strong>: {formatBytes(d.freeSpace)} free
                      of {formatBytes(d.totalSpace)}
                    </div>
                  ))}
                </div>
              </div>
            )}

            {renderTestAlert(
              isValidatingPath,
              pathValidationResult,
              storageForm.defaultDownloadPath || "directory",
            )}

            {renderErrorBanner(storageError)}

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                marginTop: "1.5rem",
              }}
            >
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={(...args: Parameters<typeof handleValidateStoragePath>) => { void handleValidateStoragePath(...args); }}
                disabled={isValidatingPath || isReadOnly}
              >
                {isValidatingPath
                  ? t(
                      "modals.gettingStarted.validating",
                      undefined,
                      "Validating...",
                    )
                  : t(
                      "modals.gettingStarted.validateDirectory",
                      undefined,
                      "Validate Directory",
                    )}
              </button>
              <div style={{ display: "flex", gap: "0.5rem" }}>
                <button
                  type="button"
                  className="btn btn-outline btn-small"
                  onClick={handlePrev}
                >
                  {t("modals.gettingStarted.previous", undefined, "Previous")}
                </button>
                {mode === "interactive" ? (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={(...args: Parameters<typeof handleSaveStorage>) => { void handleSaveStorage(...args); }}
                    disabled={isSavingStorage}
                  >
                    {isSavingStorage
                      ? t(
                          "modals.gettingStarted.saving",
                          undefined,
                          "Saving...",
                        )
                      : storageSaved
                        ? t(
                            "modals.gettingStarted.savedNext",
                            undefined,
                            "Saved ✓ Next",
                          )
                        : t(
                            "modals.gettingStarted.saveAndNext",
                            undefined,
                            "Save & Next",
                          )}
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-primary btn-small"
                    onClick={handleNext}
                  >
                    {t("modals.gettingStarted.next", undefined, "Next")}
                  </button>
                )}
              </div>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* STEP 7: Finished */}
        {/* ========================================================================= */}
        {currentStep === 7 && (
          <div style={{ textAlign: "center", padding: "1rem 0.5rem" }}>
            <div style={{ fontSize: "3rem", marginBottom: "0.5rem" }}>🎉</div>
            <p
              style={{
                color: "var(--text-muted)",
                fontSize: "0.9rem",
                lineHeight: 1.5,
                margin: "0 0 1.5rem",
              }}
            >
              {t(
                "modals.gettingStarted.finishDescription",
                undefined,
                "Your connections are set! Seedarr is ready to harvest swarm trackers, coordinate seeding, and sync with your media library.",
              )}
            </p>

            <div
              style={{
                display: "flex",
                justifyContent: "center",
                gap: "0.75rem",
                flexWrap: "wrap",
              }}
            >
              <button
                type="button"
                className="btn btn-primary btn-small"
                onClick={() => {
                  void handleFinish("/");
                }}
                style={{ padding: "0.45rem 1.25rem" }}
              >
                📊{" "}
                {t(
                  "modals.gettingStarted.goToDashboard",
                  undefined,
                  "Go to Dashboard",
                )}
              </button>
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={() => {
                  void handleFinish("/torrents");
                }}
                style={{ padding: "0.45rem 1.25rem" }}
              >
                📦{" "}
                {t(
                  "modals.gettingStarted.viewTorrents",
                  undefined,
                  "View Torrents",
                )}
              </button>
              <button
                type="button"
                className="btn btn-outline btn-small"
                onClick={() => {
                  void handleFinish("/settings/general");
                }}
                style={{ padding: "0.45rem 1.25rem" }}
              >
                ⚙️ {t("modals.gettingStarted.settings", undefined, "Settings")}
              </button>
            </div>
          </div>
        )}

        {/* ========================================================================= */}
        {/* Bottom Footer: "Don't show this guide on startup" & Step indicator */}
        {/* ========================================================================= */}
        <div
          style={{
            display: "flex",
            justifyContent: "space-between",
            alignItems: "center",
            marginTop: "1.25rem",
            paddingTop: "0.75rem",
            borderTop: "1px solid var(--border-light)",
            fontSize: "0.8rem",
            color: "var(--text-muted)",
          }}
        >
          <label
            style={{
              display: "flex",
              alignItems: "center",
              gap: "0.4rem",
              cursor: "pointer",
              userSelect: "none",
            }}
          >
            <input
              type="checkbox"
              checked={dontShowAgain}
              onChange={(e) => { handleDontShowChange(e.target.checked); }}
              style={{
                cursor: "pointer",
                accentColor: "var(--accent, #c8a84e)",
              }}
            />
            <span>
              {t(
                "modals.gettingStarted.dontShowAgain",
                undefined,
                "Don't show this guide on startup",
              )}
            </span>
          </label>

          <span>
            {t(
              "modals.gettingStarted.stepCount",
              { current: currentStep + 1, total: steps.length },
              `Step ${currentStep + 1} of ${steps.length}`,
            )}
          </span>
        </div>
      </div>
    </div>
  );
}

export default GettingStartedModal;
