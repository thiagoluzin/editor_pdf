# S18 — Pré-processamento de imagem (base do OCR)

**Fase 5 · Tamanho: M · Depende de: S08 · Risco: baixo**

## Objetivo

Preparar páginas escaneadas/fotografadas para o OCR: deskew, denoise, contraste,
orientação, correção de perspectiva.

## Tarefas

1. Adicionar OpenCvSharp (registrar em `DEPENDENCIAS.md` com licença verificada).
2. `PDFStudio.ImageEngine`, pipeline configurável, cada etapa isolada e testável:
   - `ToGrayscale`
   - `EstimateSkew` (Hough / minAreaRect) + `Deskew`
   - `Denoise` (fastNlMeans, leve)
   - `Binarize` (Otsu e adaptativo, escolhível)
   - `NormalizeContrast` (CLAHE)
   - `DetectOrientation` (0/90/180/270 — heurística + confiança)
   - `CorrectPerspective` (detecção de contorno de folha, opcional)
3. `PreprocessOptions` com perfil `Scanner`, `Foto de celular`, `Original`.
4. Preview lado a lado (antes/depois) para o usuário escolher o perfil.
5. Tudo com `CancellationToken` e sem travar a UI.

## Definição de pronto

- [ ] Página escaneada torta (5–7°) fica alinhada
- [ ] Foto de documento com sombra melhora visivelmente o contraste
- [ ] Orientação detectada corretamente em 10 amostras (0/90/180/270)
- [ ] Preview antes/depois funciona
- [ ] Processar 50 páginas sem estouro de memória

## Não fazer

- Nenhum OCR aqui (S19).
- Nenhuma edição de imagem do usuário (recorte, redesenho) — isso é S20.
- Não aplicar o pré-processamento no PDF salvo por padrão (é só para OCR).

## Commit

`git commit -m "S18: pré-processamento de imagem (deskew, denoise, binarização)"`
